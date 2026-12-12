package core

// Stats 只累计直接命中，窗口邻居不改变两组总数。
type Stats struct {
	ByLevel  map[string]int `json:"by_level"`
	BySource map[string]int `json:"by_source"`
}

func NewStats() *Stats {
	return &Stats{ByLevel: make(map[string]int), BySource: make(map[string]int)}
}

func (s *Stats) Add(ev Event) *Error {
	if ev.Role != RoleContext {
		s.ByLevel[ev.Level]++
		s.BySource[ev.Path]++
	}
	return nil
}
