//go:build windows

package core

import (
	"os"
	"testing"
	"unsafe"

	"golang.org/x/sys/windows"
)

func TestPrivateHistoryWindowsACLAllowsOnlyUserAndSystem(t *testing.T) {
	report := NewRetryReport(3, "constant", 1, t.TempDir())
	defer report.Close()
	for i := 1; i <= 2; i++ {
		if err := report.AppendAttempt(AttemptRecord{Attempt: i}); err != nil {
			t.Fatal(err)
		}
	}
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	for _, path := range []string{report.history.dir, report.history.file.Name()} {
		sd, err := windows.GetNamedSecurityInfo(path, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
		if err != nil {
			t.Fatal(err)
		}
		dacl, _, err := sd.DACL()
		if err != nil || dacl == nil || dacl.AceCount != 2 {
			t.Fatalf("DACL不私有：%v %v", sd, err)
		}
		for i := uint32(0); i < uint32(dacl.AceCount); i++ {
			var ace *windows.ACCESS_ALLOWED_ACE
			if err := windows.GetAce(dacl, i, &ace); err != nil {
				t.Fatal(err)
			}
			sid := (*windows.SID)(unsafe.Pointer(&ace.SidStart)).String()
			if ace.Header.AceType != windows.ACCESS_ALLOWED_ACE_TYPE || (sid != user.User.Sid.String() && sid != "S-1-5-18") {
				t.Fatalf("出现其他允许主体：%s", sid)
			}
		}
		if path == report.history.dir {
			control, _, err := sd.Control()
			if err != nil || control&windows.SE_DACL_PROTECTED == 0 {
				t.Fatalf("私有目录仍继承宽松DACL：%v %v", control, err)
			}
		}
		t.Logf("已核实私有ACL：%s", path)
	}
	if err := report.Close(); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(report.history.dir); err == nil {
		t.Fatal("关闭未清理目录")
	}
}
