package core

import "sort"

func sortEntries(files []FileEntry, field string) {
	sort.SliceStable(files, func(i, j int) bool {
		return ranksBefore(files[i], files[j], field)
	})
}

func applyStamps(files []FileEntry, field string) {
	for i := range files {
		files[i].Stamp = FormatMtime(files[i].Mtime)
		switch field {
		case TimeAtime:
			files[i].AtimeStamp = FormatMtime(files[i].Atime)
			files[i].ChosenStamp = files[i].AtimeStamp
		case TimeCtime:
			files[i].CtimeStamp = FormatMtime(files[i].Ctime)
			files[i].ChosenStamp = files[i].CtimeStamp
		default:
			files[i].ChosenStamp = files[i].Stamp
		}
	}
}
