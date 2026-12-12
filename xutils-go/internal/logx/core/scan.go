package core

import (
	"bufio"
	"bytes"
	"fmt"
	"io"
	"os"
	"strings"
	"unicode/utf8"
)

// scanReader 每次只保留当前物理行和解析前态；先验证整份字节，再决定静态错误。
func scanReader(reader io.Reader, display string, input Input, emit func(Event) *Error) *Error {
	validated := &encodingReader{reader: reader}
	scanner := bufio.NewScanner(validated)
	scanner.Buffer(make([]byte, 64*1024), int(^uint(0)>>1))
	scanner.Split(physicalLine)
	ext := Extractor{input: input, bomDone: true}
	var first *Error
	for scanner.Scan() {
		if first != nil {
			continue
		}
		line := scanner.Text()
		if ext.lineNo == 0 {
			line = strings.TrimPrefix(line, utf8BOM)
			if input.Format != "jsonl" {
				// 保持旧Load+extractLoaded+Extractor的文本首BOM兼容行为。
				line = strings.TrimPrefix(strings.TrimPrefix(line, utf8BOM), utf8BOM)
			}
		}
		ev, ok, err := ext.emitLine(line)
		if err != nil {
			first = err
			continue
		}
		if ok {
			first = emit(ev)
		}
	}
	if err := scanner.Err(); err != nil {
		return &Error{Code: CodeIOError, Message: fmt.Sprintf("读取失败：'%s'：%v", display, err)}
	}
	if validated.nul {
		return &Error{Code: CodeBinaryFile, Message: fmt.Sprintf("二进制文件（含 NUL）：'%s'", display)}
	}
	if validated.invalid || len(validated.carry) != 0 {
		return &Error{Code: CodeInvalidEncoding, Message: fmt.Sprintf("非法 UTF-8：'%s'", display)}
	}
	return first
}

func physicalLine(data []byte, atEOF bool) (int, []byte, error) {
	if i := bytes.IndexAny(data, "\r\n"); i >= 0 {
		if data[i] == '\r' && i+1 == len(data) && !atEOF {
			return 0, nil, nil
		}
		n := i + 1
		if data[i] == '\r' && n < len(data) && data[n] == '\n' {
			n++
		}
		return n, data[:i], nil
	}
	if atEOF && len(data) != 0 {
		return len(data), data, nil
	}
	return 0, nil, nil
}

type encodingReader struct {
	reader       io.Reader
	carry        []byte
	nul, invalid bool
}

func (r *encodingReader) Read(p []byte) (int, error) {
	n, err := r.reader.Read(p)
	data := p[:n]
	if bytes.IndexByte(data, 0) >= 0 {
		r.nul = true
	}
	if !r.invalid {
		if len(r.carry) != 0 {
			for len(data) != 0 && !utf8.FullRune(r.carry) {
				r.carry = append(r.carry, data[0])
				data = data[1:]
			}
			if utf8.FullRune(r.carry) {
				if !utf8.Valid(r.carry) {
					r.invalid = true
				}
				r.carry = nil
			}
		}
		if len(data) != 0 && !utf8.Valid(data) {
			i := len(data) - 1
			for i > 0 && !utf8.RuneStart(data[i]) {
				i--
			}
			if utf8.FullRune(data[i:]) || !utf8.Valid(data[:i]) {
				r.invalid = true
			} else {
				r.carry = append(r.carry[:0], data[i:]...)
			}
		}
	}
	return n, err
}

func scanPath(path string, stdin io.Reader, input Input, emit func(Event) *Error) *Error {
	if path == "-" {
		if stdin == nil {
			stdin = os.Stdin
		}
		return scanReader(stdin, path, input, emit)
	}
	info, err := os.Stat(path)
	if err != nil {
		return classifyStat(path, err)
	}
	if !info.Mode().IsRegular() {
		return &Error{Code: CodeNotAFile, Message: fmt.Sprintf("不是普通文件：'%s'", path)}
	}
	file, err := os.Open(path)
	if err != nil {
		return classifyStat(path, err)
	}
	defer file.Close()
	return scanReader(file, path, input, emit)
}

// ScanFilesTo 使用同一解析/过滤/窗口模型，将选中事件逐个交付；调用方负责最终排序。
func ScanFilesTo(userPaths, files []string, stdin io.Reader, filter Filter, exclude []string, ctx Context, input Input, emit func(Event) *Error) Outcome {
	input = input.ForFilter(filter)
	rep := emptyReport(userPaths, filter, exclude, ctx)
	for i, path := range files {
		var window *StreamWindow
		if ctx.Enabled() {
			window = NewStreamWindow(ctx)
		}
		err := scanPath(path, stdin, input, func(ev Event) *Error {
			ev.Path, ev.FileIndex = path, i
			rep.Scanned++
			hit := filter.Match(ev)
			if hit {
				rep.Matched++
			}
			if window == nil {
				if hit {
					return emit(ev)
				}
				return nil
			}
			for _, selected := range window.Push(ev, hit) {
				if err := emit(selected); err != nil {
					return err
				}
			}
			return nil
		})
		if err != nil {
			return Outcome{ExitCode: exitFor(err), Err: err}
		}
	}
	return Outcome{ExitCode: ExitOK, Report: rep}
}
