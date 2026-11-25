//go:build windows

package core

import (
	"context"
	"golang.org/x/sys/windows"
	"os"
	"testing"
	"unsafe"
)

func TestPrivateSpoolAndStageWindowsACL(t *testing.T) {
	s := newRecordStore(context.Background(), 1, t.TempDir())
	defer s.close()
	if e := s.append([]byte("synthetic"), 1); e != nil {
		t.Fatal(e)
	}
	stage, e := s.newStage()
	if e != nil {
		t.Fatal(e)
	}
	defer func() { _ = stage.Close(); _ = os.Remove(stage.Name()) }()
	user, e := windows.GetCurrentProcessToken().GetTokenUser()
	if e != nil {
		t.Fatal(e)
	}
	for _, p := range []string{s.dir, s.file.Name(), stage.Name()} {
		sd, e := windows.GetNamedSecurityInfo(p, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
		if e != nil {
			t.Fatal(e)
		}
		acl, _, e := sd.DACL()
		if e != nil || acl == nil || acl.AceCount != 2 {
			t.Fatalf("非私有DACL：%v %v", sd, e)
		}
		for i := uint32(0); i < uint32(acl.AceCount); i++ {
			var ace *windows.ACCESS_ALLOWED_ACE
			if e = windows.GetAce(acl, i, &ace); e != nil {
				t.Fatal(e)
			}
			sid := (*windows.SID)(unsafe.Pointer(&ace.SidStart)).String()
			if ace.Header.AceType != windows.ACCESS_ALLOWED_ACE_TYPE || (sid != "S-1-5-18" && sid != user.User.Sid.String()) {
				t.Fatalf("出现额外允许主体：%s", sid)
			}
		}
		if p == s.dir {
			control, _, e := sd.Control()
			if e != nil || control&windows.SE_DACL_PROTECTED == 0 {
				t.Fatal("私有目录继承了父ACL")
			}
		}
	}
}
