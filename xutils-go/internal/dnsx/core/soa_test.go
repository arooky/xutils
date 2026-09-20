package core

import (
	"encoding/json"
	"strings"
	"testing"
)

func TestFormatSOAValue(t *testing.T) {
	t.Parallel()
	d := SOAData{
		MName:   "ns.dnsx-stub.test.",
		RName:   "hostmaster.dnsx-stub.test.",
		Serial:  2026010101,
		Refresh: 3600,
		Retry:   600,
		Expire:  86400,
		Minimum: 300,
	}
	want := "ns.dnsx-stub.test. hostmaster.dnsx-stub.test. 2026010101 3600 600 86400 300"
	if got := FormatSOAValue(d); got != want {
		t.Fatalf("value=%q", got)
	}
	zero := SOAData{MName: "ns.", RName: "a.", Serial: 0, Refresh: 0, Retry: 0, Expire: 0, Minimum: 0}
	if got := FormatSOAValue(zero); got != "ns. a. 0 0 0 0 0" {
		t.Fatalf("零值 value=%q", got)
	}
	recs := classifySOA([]SOAData{zero})
	if len(recs) != 1 {
		t.Fatalf("classify：%+v", recs)
	}
	raw, err := json.Marshal(recs[0])
	if err != nil {
		t.Fatal(err)
	}
	s := string(raw)
	for _, key := range []string{`"serial":0`, `"refresh":0`, `"retry":0`, `"expire":0`, `"minimum":0`} {
		if !strings.Contains(s, key) {
			t.Fatalf("0 仍应输出 %s：%s", key, s)
		}
	}
}
