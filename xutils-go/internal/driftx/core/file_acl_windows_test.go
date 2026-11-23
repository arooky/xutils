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

func TestOverwritePreservesRestrictedDACL(t *testing.T) {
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
	old := replaceSnapshot
	defer func() { replaceSnapshot = old }()
	replaceSnapshot = func(tmp, dest string) error {
		if got := fileDACL(t, tmp); got != want {
			t.Errorf("暂存DACL被放宽：want=%s got=%s", want, got)
		}
		return old(tmp, dest)
	}
	if err := writeSnapshotBytes(p, []byte("synthetic-secret")); err != nil {
		t.Fatal(err)
	}
	if got := fileDACL(t, p); got != want {
		t.Errorf("覆盖后目标DACL改变：want=%s got=%s", want, got)
	}
	assertNoDriftxTemp(t, filepath.Dir(p))
}

func TestProtectedTemporaryFileBeforeFirstWriteAndACLFailure(t *testing.T) {
	token := windows.GetCurrentProcessToken()
	user, err := token.GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	sd, err := windows.SecurityDescriptorFromString("D:P(A;;FA;;;" + user.User.Sid.String() + ")")
	if err != nil {
		t.Fatal(err)
	}
	acl, _, _ := sd.DACL()
	dir := t.TempDir()
	p := filepath.Join(dir, "target.json")
	old := []byte("synthetic-original")
	if err = os.WriteFile(p, old, 0600); err != nil {
		t.Fatal(err)
	}
	if err = windows.SetNamedSecurityInfo(p, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION|windows.PROTECTED_DACL_SECURITY_INFORMATION, nil, nil, acl, nil); err != nil {
		t.Fatal(err)
	}
	f, err := createSnapshotTemp(dir, 0600, true, p)
	if err != nil {
		t.Fatal(err)
	}
	if fi, err := f.Stat(); err != nil || fi.Size() != 0 {
		t.Fatal("检查ACL之前已写数据")
	}
	if fileDACL(t, f.Name()) != fileDACL(t, p) {
		t.Error("写入前暂存ACL不等于受限目标")
	}
	_ = f.Close()
	_ = os.Remove(f.Name())
	read := readSnapshotSecurity
	defer func() { readSnapshotSecurity = read }()
	readSnapshotSecurity = func(string, windows.SE_OBJECT_TYPE, windows.SECURITY_INFORMATION) (*windows.SECURITY_DESCRIPTOR, error) {
		return nil, windows.ERROR_ACCESS_DENIED
	}
	if err = writeSnapshotBytes(p, []byte("new-sensitive-value")); !errors.Is(err, windows.ERROR_ACCESS_DENIED) {
		t.Fatalf("读取目标ACL失败未保守退出：%v", err)
	}
	if b, e := os.ReadFile(p); e != nil || !bytes.Equal(b, old) {
		t.Fatal("ACL读取失败改写了原目标")
	}
	assertNoDriftxTemp(t, dir)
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
