//go:build windows

package core

import (
	"os"
	"os/exec"
	"sync"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

// jobByCmd 把 Job 句柄绑到 *exec.Cmd，避免 PID 复用。
var jobByCmd sync.Map // *exec.Cmd -> windows.Handle

func prepareSysProcAttr(cmd *exec.Cmd) {
	// 挂起启动：先 Assign 再恢复，避免孙子在入 Job 之前出生（设计文档 §9）。
	cmd.SysProcAttr = &syscall.SysProcAttr{
		CreationFlags: windows.CREATE_SUSPENDED,
	}
}

func attachProcessTree(cmd *exec.Cmd) {
	if cmd.Process == nil {
		return
	}
	pid := uint32(cmd.Process.Pid)
	defer resumeProcess(pid)

	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return
	}
	var info windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	info.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err := windows.SetInformationJobObject(
		job,
		windows.JobObjectExtendedLimitInformation,
		uintptr(unsafe.Pointer(&info)),
		uint32(unsafe.Sizeof(info)),
	); err != nil {
		_ = windows.CloseHandle(job)
		return
	}
	if err := assignPIDToJob(job, pid); err != nil {
		_ = windows.CloseHandle(job)
		return
	}
	jobByCmd.Store(cmd, job)
}

func assignPIDToJob(job windows.Handle, pid uint32) error {
	access := uint32(windows.PROCESS_SET_QUOTA | windows.PROCESS_TERMINATE)
	h, err := windows.OpenProcess(access, false, pid)
	if err != nil {
		return err
	}
	defer windows.CloseHandle(h)
	return windows.AssignProcessToJobObject(job, h)
}

// processSuspendResume 是 PROCESS_SUSPEND_RESUME。用一次 NtResumeProcess 恢复挂起进程，
// 避免枚举全系统线程把单次超时预算吃掉。
const processSuspendResume = 0x0800

var ntResumeProcess = windows.NewLazySystemDLL("ntdll.dll").NewProc("NtResumeProcess")

func resumeProcess(pid uint32) {
	if ntResume(pid) == nil {
		return
	}
	resumeProcessByThreads(pid)
}

func ntResume(pid uint32) error {
	h, err := windows.OpenProcess(processSuspendResume, false, pid)
	if err != nil {
		return err
	}
	defer windows.CloseHandle(h)
	status, _, callErr := ntResumeProcess.Call(uintptr(h))
	if status != 0 {
		if callErr != nil && callErr != windows.ERROR_SUCCESS {
			return callErr
		}
		return syscall.Errno(status)
	}
	return nil
}

func resumeProcessByThreads(pid uint32) {
	snap, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPTHREAD, 0)
	if err != nil {
		return
	}
	defer windows.CloseHandle(snap)
	var te windows.ThreadEntry32
	te.Size = uint32(unsafe.Sizeof(te))
	if err := windows.Thread32First(snap, &te); err != nil {
		return
	}
	for {
		if te.OwnerProcessID == pid {
			th, err := windows.OpenThread(windows.THREAD_SUSPEND_RESUME, false, te.ThreadID)
			if err == nil {
				_, _ = windows.ResumeThread(th)
				_ = windows.CloseHandle(th)
			}
		}
		if err := windows.Thread32Next(snap, &te); err != nil {
			break
		}
	}
}

func killProcessTree(cmd *exec.Cmd) {
	if v, ok := jobByCmd.Load(cmd); ok {
		_ = windows.TerminateJobObject(v.(windows.Handle), 1)
		return
	}
	if cmd.Process != nil {
		_ = cmd.Process.Kill()
	}
}

func releaseProcessTree(cmd *exec.Cmd) {
	if v, ok := jobByCmd.LoadAndDelete(cmd); ok {
		_ = windows.CloseHandle(v.(windows.Handle))
	}
}

// ForwardSignal 在 Windows 上用 Job Object 终止整树（os.Process.Signal 不可靠）。
func ForwardSignal(cmd *exec.Cmd, sig os.Signal) {
	_ = sig
	killProcessTree(cmd)
}

// InterruptSignals Windows 仅监听 Ctrl+C。
func InterruptSignals() []os.Signal {
	return []os.Signal{os.Interrupt}
}

// ExitCodeForSignal Windows 中断统一 130。
func ExitCodeForSignal(sig os.Signal) int {
	_ = sig
	return ExitInterrupted
}
