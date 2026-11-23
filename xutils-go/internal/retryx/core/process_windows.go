//go:build windows

package core

import (
	"fmt"
	"os"
	"os/exec"
	"sync"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

var jobByCmd sync.Map

func prepareSysProcAttr(cmd *exec.Cmd) {
	// 独立控制台进程组避免终端信号先让快速父进程退出，抢在waitx收到取消之前。
	cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: windows.CREATE_SUSPENDED | windows.CREATE_NEW_PROCESS_GROUP}
}
func attachProcessTree(cmd *exec.Cmd) error {
	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return err
	}
	// 保留retryx既有正常结束语义：关闭Job时终止仍在Job内的后代。
	var info windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	info.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err := windows.SetInformationJobObject(job, windows.JobObjectExtendedLimitInformation, uintptr(unsafe.Pointer(&info)), uint32(unsafe.Sizeof(info))); err != nil {
		_ = windows.CloseHandle(job)
		return err
	}
	handle, err := windows.OpenProcess(windows.PROCESS_SET_QUOTA|windows.PROCESS_TERMINATE, false, uint32(cmd.Process.Pid))
	if err != nil {
		_ = windows.CloseHandle(job)
		return err
	}
	defer windows.CloseHandle(handle)
	if err := windows.AssignProcessToJobObject(job, handle); err != nil {
		_ = windows.CloseHandle(job)
		return err
	}
	if err := resumeOwnedProcess(uint32(cmd.Process.Pid)); err != nil {
		_ = windows.TerminateJobObject(job, 1)
		_ = windows.CloseHandle(job)
		return err
	}
	jobByCmd.Store(cmd, job)
	return nil
}

func resumeOwnedProcess(pid uint32) error {
	// 只用官方线程API恢复本次挂起进程拥有的线程。
	snapshot, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPTHREAD, 0)
	if err != nil {
		return err
	}
	defer windows.CloseHandle(snapshot)
	var entry windows.ThreadEntry32
	entry.Size = uint32(unsafe.Sizeof(entry))
	if err := windows.Thread32First(snapshot, &entry); err != nil {
		return err
	}
	resumed := false
	for {
		if entry.OwnerProcessID == pid {
			thread, err := windows.OpenThread(windows.THREAD_SUSPEND_RESUME, false, entry.ThreadID)
			if err != nil {
				return err
			}
			_, err = windows.ResumeThread(thread)
			_ = windows.CloseHandle(thread)
			if err != nil {
				return err
			}
			resumed = true
		}
		if err := windows.Thread32Next(snapshot, &entry); err != nil {
			if err != windows.ERROR_NO_MORE_FILES {
				return err
			}
			break
		}
	}
	if !resumed {
		return fmt.Errorf("未找到新进程的挂起线程")
	}
	return nil
}
func releaseProcessTree(cmd *exec.Cmd) {
	if value, ok := jobByCmd.LoadAndDelete(cmd); ok {
		_ = windows.CloseHandle(value.(windows.Handle))
	}
}
func killProcessTree(cmd *exec.Cmd) {
	if value, ok := jobByCmd.Load(cmd); ok {
		_ = windows.TerminateJobObject(value.(windows.Handle), 1)
	} else if cmd.Process != nil {
		_ = cmd.Process.Kill()
	}
}
func ForwardSignal(cmd *exec.Cmd, _ os.Signal) { killProcessTree(cmd) }

// InterruptSignals Windows仅监听Ctrl+C。
func InterruptSignals() []os.Signal { return []os.Signal{os.Interrupt} }

// ExitCodeForSignal Windows中断沿用130。
func ExitCodeForSignal(_ os.Signal) int { return ExitInterrupted }
