//go:build windows

package core

import (
	"bytes"
	"errors"
	"golang.org/x/sys/windows"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestSnapshotConflictPreservesRestrictedDACL(t *testing.T) {
	token := windows.GetCurrentProcessToken()
	user, err := token.GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	restricted, err := windows.SecurityDescriptorFromString("D:P(A;;FA;;;" + user.User.Sid.String() + ")")
	if err != nil {
		t.Fatal(err)
	}
	acl, _, err := restricted.DACL()
	if err != nil {
		t.Fatal(err)
	}
	p := filepath.Join(t.TempDir(), "snapshot.json")
	if err := os.WriteFile(p, []byte("old"), 0600); err != nil {
		t.Fatal(err)
	}
	if err := windows.SetNamedSecurityInfo(p, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION|windows.PROTECTED_DACL_SECURITY_INFORMATION, nil, nil, acl, nil); err != nil {
		t.Fatal(err)
	}
	want := fileDACL(t, p)
	if err := writeSnapshotBytes(p, []byte("synthetic-secret")); !errors.Is(err, errSnapshotConflict) {
		t.Fatalf("应拒绝写入：%v", err)
	}
	if got, err := os.ReadFile(p); err != nil || !bytes.Equal(got, []byte("old")) {
		t.Fatalf("原目标已变：%q %v", got, err)
	}
	if got := fileDACL(t, p); got != want {
		t.Errorf("原目标DACL已变：want=%s got=%s", want, got)
	}
	assertNoDriftxTemp(t, filepath.Dir(p))
}

func fileDACL(t *testing.T, p string) string {
	t.Helper()
	sd, err := windows.GetNamedSecurityInfo(p, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
	if err != nil {
		t.Fatal(err)
	}
	// AUTO_INHERITED记录系统处理过继承，不改变ACE及DACL保护的实际授权。
	return strings.ReplaceAll(sd.String(), "AI", "")
}
