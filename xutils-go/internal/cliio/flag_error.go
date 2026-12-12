package cliio

import (
	"fmt"

	"github.com/spf13/pflag"
)

// FlagError 仅供标准错误显示。调用者仍负责脱敏、JSON 原始消息和退出码。
func FlagError(err error) string {
	switch e := err.(type) {
	case *pflag.NotExistError:
		if e.GetSpecifiedShortnames() != "" {
			return "未知短选项 -" + e.GetSpecifiedName()
		}
		return "未知选项 --" + e.GetSpecifiedName()
	case *pflag.ValueRequiredError:
		return fmt.Sprintf("选项 --%s 需要一个值。%s", e.GetFlag().Name, e.GetFlag().Usage)
	case *pflag.InvalidValueError:
		return fmt.Sprintf("选项 --%s 的值 %q 无效。%s", e.GetFlag().Name, e.GetValue(), e.GetFlag().Usage)
	case *pflag.InvalidSyntaxError:
		return "选项格式错误：" + e.GetSpecifiedFlag()
	default:
		return "参数错误：" + err.Error()
	}
}
