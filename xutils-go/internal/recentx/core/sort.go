package core

import "sort"

func sortEntries(files []FileEntry) {
	sort.SliceStable(files, func(i, j int) bool {
		if !files[i].Mtime.Equal(files[j].Mtime) {
			return files[i].Mtime.After(files[j].Mtime)
		}
		return files[i].Path < files[j].Path
	})
}
