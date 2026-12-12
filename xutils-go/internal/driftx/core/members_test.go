package core

import (
	"strings"
	"testing"
)

func TestRejectDuplicateAndAliasedMembers(t *testing.T) {
	const head = `{"schema":"driftx.snapshot.v1","path":[],"tools":[],"env":[]`
	for _, suffix := range []string{
		`,"schema":"driftx.snapshot.v1"}`,
		`,"sch\u0065ma":"driftx.snapshot.v1"}`,
		`,"Schema":"driftx.snapshot.v2"}`,
		`,"\u017fchema":"driftx.snapshot.v2"}`,
		`,"PATH":[]}`, `,"Env":[]}`, `,"TOOLS":[]}`, `,"ENV_STATES":null}`,
		`,"extension":{"nested":[{"a":1,"\u0061":2}]}}`,
	} {
		if _, e := ReadDocument(writeSnap(t, head+suffix)); e == nil || e.Code != CodeInvalidSnapshot {
			t.Fatal(suffix, e)
		}
	}
	for _, body := range []string{
		`{"schema":"driftx.snapshot.v1","path":[],"env":[{"name":"A","set":true,"Value":"private-marker"}],"tools":[]}`,
		`{"schema":"driftx.snapshot.v1","path":[],"env":[{"name":"A","set":true,"value":"private-marker","value":null}],"tools":[]}`,
		`{"schema":"driftx.snapshot.v1","path":[],"tools":[{"name":"git","name":"go"}],"env":[]}`,
		`{"schema":"driftx.snapshot.v1","path":[],"tools":[{"name":"git","FOUND":true}],"env":[]}`,
	} {
		if _, e := ReadDocument(writeSnap(t, body)); e == nil || e.Code != CodeInvalidSnapshot || strings.Contains(e.Message, "private-marker") {
			t.Fatal(e)
		}
	}
	if _, e := ReadDocument(writeSnap(t, head+`,"extension":{"other":1e900}}`)); e != nil {
		t.Fatal("非冲突 v1 扩展应可读", e)
	}
}

func TestStateMembersCannotCarryRawValues(t *testing.T) {
	const base = `{"schema":"driftx.snapshot.v2","path":[],"tools":[],"env":[],"capture_scope":["tools","env"],"env_states":[{"name":"X","state":"unset"}]}`
	for _, pair := range [][2]string{
		{`"env":[]`, `"env":[],"os":null`},
		{`"env":[]`, `"env":[{"name":"X","set":true,"value":"private-marker"}],"env":[]`},
		{`"env":[]`, `"env":[],"ENV":[]`},
		{`"env":[]`, `"env":[],"value":"private-marker"`},
		{`"env":[]`, `"env":[],"native_path":false`},
		{`"state":"unset"`, `"state":"unset","state":"empty"`},
		{`"state":"unset"`, `"state":"unset","value":"private-marker"`},
		{`"name":"X"`, `"name":"X","\u006eame":"X"`},
		{`"tools":[]`, `"tools":[{"name":"go","found":false,"value":"private-marker"}]`},
		{`"tools":[]`, `"tools":[{"name":"go","found":false},{"name":"go","found":false}]`},
		{`"tools":[]`, `"tools":[{"name":"go","found":null}]`},
	} {
		text := strings.Replace(base, pair[0], pair[1], 1)
		if _, e := ReadDocument(writeSnap(t, text)); e == nil || e.Code != CodeInvalidSnapshot || strings.Contains(e.Message, "private-marker") {
			t.Fatal(pair, e)
		}
	}
}
