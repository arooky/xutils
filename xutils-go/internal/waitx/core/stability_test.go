package core

import (
	"context"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestOpenedFileDeterminesWindow(t *testing.T) {
	p := filepath.Join(t.TempDir(), "file")
	if err := os.WriteFile(p, []byte("x"), 0600); err != nil {
		t.Fatal(err)
	}
	r := inspectFile(context.Background(), Options{Target: p, Contains: "ready"}, func(name string) (*os.File, error) {
		if err := os.Rename(name, name+".old"); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(name, []byte("ready"), 0600); err != nil {
			t.Fatal(err)
		}
		return openForProbe(name)
	})
	if !r.OK || r.Detail != "window 5 bytes" {
		t.Fatalf("替换后窗口不对 %+v", r)
	}
}

func TestStabilityObservations(t *testing.T) {
	p := filepath.Join(t.TempDir(), "item")
	start := time.Unix(1000, 0)
	write := func(data string) {
		t.Helper()
		if err := os.WriteFile(p, []byte(data), 0600); err != nil {
			t.Fatal(err)
		}
		if err := os.Chtimes(p, start, start); err != nil {
			t.Fatal(err)
		}
	}
	var s stability
	check := func(dt time.Duration, ok bool) {
		t.Helper()
		sample := inspectFile(context.Background(), Options{Target: p, Contains: "yes"}, openForProbe)
		r := s.sample(sample, start.Add(dt*time.Second), 2*time.Second)
		if r.OK != ok {
			t.Fatalf("时刻 %d 结果 %+v", dt, r)
		}
	}
	write("yes")
	check(0, false)
	check(1, false)
	check(2, true)
	write("yes2")
	check(3, false)
	if err := os.Rename(p, p+".old"); err != nil {
		t.Fatal(err)
	}
	write("yes2")
	check(5, false)
	check(7, true)
	write("nope")
	check(8, false)
	write("yes2")
	check(9, false)
	if err := os.Remove(p); err != nil {
		t.Fatal(err)
	}
	check(10, false)
	write("yes2")
	check(11, false)
	check(13, true)
	if err := os.Chtimes(p, start, start.Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	check(14, false)
}
