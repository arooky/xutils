package core

import (
	"fmt"
	"math"
	"strconv"
	"strings"
)

// Parse 把用户字面量解析为 uint32 位模式。失败返回 invalid_input。
func Parse(raw string) (bits uint32, input string, errObj *Error) {
	input = strings.TrimSpace(raw)
	if input == "" {
		return 0, input, &Error{
			Code:    CodeInvalidInput,
			Message: "状态码为空",
		}
	}

	if strings.HasPrefix(input, "0x") || strings.HasPrefix(input, "0X") {
		hexPart := input[2:]
		if hexPart == "" {
			return 0, input, invalidLiteral(input)
		}
		v, err := strconv.ParseUint(hexPart, 16, 32)
		if err != nil {
			return 0, input, invalidLiteral(input)
		}
		return uint32(v), input, nil
	}

	v, err := strconv.ParseInt(input, 10, 64)
	if err != nil {
		return 0, input, invalidLiteral(input)
	}
	if v >= 0 {
		if uint64(v) > math.MaxUint32 {
			return 0, input, invalidLiteral(input)
		}
		return uint32(v), input, nil
	}
	if v < math.MinInt32 {
		return 0, input, invalidLiteral(input)
	}
	return uint32(int32(v)), input, nil
}

func invalidLiteral(input string) *Error {
	return &Error{
		Code:    CodeInvalidInput,
		Message: fmt.Sprintf("%s: 无法解析为十进制或 0x 十六进制状态码", input),
	}
}

// FormatHex 渲染 0x + 大写十六进制（无多余前导零，至少一位）。
func FormatHex(bits uint32) string {
	return fmt.Sprintf("0x%X", bits)
}

// ValueOf 从位模式构造三写法。
func ValueOf(bits uint32) ValueBits {
	return ValueBits{
		Unsigned: bits,
		Signed:   int32(bits),
		Hex:      FormatHex(bits),
	}
}
