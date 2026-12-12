package cli

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"testing"
)

// 每条索引引用可识别的正文和可选警告；强制外存以覆盖跨缓冲和反向定位。
func replayFixture(t testing.TB, mode string, count int) (*batch, []byte, []byte) {
	t.Helper()
	s := &scratch{}
	t.Cleanup(func() {
		if err := s.close(); err != nil {
			t.Error(err)
		}
	})
	b := &batch{body: spool{owner: s}, index: spool{owner: s}}
	rows := make([]row, count)
	var all, body, warn bytes.Buffer
	for i := range rows {
		start := all.Len()
		fmt.Fprintf(&all, "%08d %096d\n", i, i)
		end := all.Len()
		if mode == "warnings" && i%17 == 0 {
			fmt.Fprintf(&all, "warning %d\n", i)
		}
		rows[i] = row{start: int64(start), end: int64(end), next: int64(all.Len())}
	}
	if _, err := b.body.Write(all.Bytes()); err != nil {
		t.Fatal(err)
	}
	var buf [indexBytes]byte
	for i := range rows {
		j := i
		switch mode {
		case "blocks":
			j = (i + count/2) % count
		case "random":
			j = i * 7919 % count
		}
		r := rows[j]
		if err := r.write(&b.index, &buf); err != nil {
			t.Fatal(err)
		}
		body.Write(all.Bytes()[r.start:r.end])
		warn.Write(all.Bytes()[r.end:r.next])
	}
	if err := b.prepare(context.Background()); err != nil {
		t.Fatal(err)
	}
	b.sort = mode == "random" || mode == "blocks"
	return b, body.Bytes(), warn.Bytes()
}

func TestReplaySegments(t *testing.T) {
	for _, mode := range []string{"plain", "warnings", "blocks", "random"} {
		t.Run(mode, func(t *testing.T) {
			batch, body, warn := replayFixture(t, mode, 4096)
			for _, w := range []bool{false, true} {
				var got bytes.Buffer
				want := body
				if w {
					want = warn
				}
				if err := batch.replay(context.Background(), &got, w); err != nil {
					t.Fatal(err)
				}
				if !bytes.Equal(got.Bytes(), want) {
					t.Fatalf("回放与索引不符，警告=%v", w)
				}
			}
		})
	}
}

func BenchmarkReplaySegments(b *testing.B) {
	for _, mode := range []string{"plain", "warnings", "blocks", "random"} {
		b.Run(mode, func(b *testing.B) {
			batch, _, _ := replayFixture(b, mode, 32768)
			b.ReportAllocs()
			b.ResetTimer()
			for i := 0; i < b.N; i++ {
				if err := batch.replay(context.Background(), io.Discard, false); err != nil {
					b.Fatal(err)
				}
			}
		})
	}
}
