package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §3.4、§15）。

const helpHeader = `retryx — 命令重试执行器（until cmd; do sleep N; done 的现代、可观测替代）

以可配置的退避策略重复执行外部命令直至成功或耗尽尝试次数。
只负责调度与重试；命令 stdout/stderr 透传，不修改任何系统状态。
选项与外部命令必须用 -- 分隔。

用法：
  retryx [选项] -- 命令 [命令参数...]

`

const helpExamples = `示例：
  # 基础重试（默认 3 次、常数延迟 1s）
  retryx -- curl -sf https://example.com/health
  #   retryx: attempt 1/3 failed (exit 7), retrying in 1s...
  #   任一次成功 → 退出码 0；命令 stdout/stderr 透传

  # 指数退避 + jitter + 单次超时
  retryx --max-attempts 5 --delay 2s --backoff exponential --jitter --timeout 30s -- npm run build
  #   退避约 2s、4s、8s、16s（±25% jitter）；单次超时视为退出码 124 并继续重试

  # 退出码白名单 + 全局超时
  retryx --retry-on-exit 1,126 --timeout-total 60s -- ./flaky-script.sh
  #   仅退出码 1 或 126 触发重试；全局超时后退出码 124

  # JSON 机器轨（stdout 只放 envelope；命令 stdout 改走 stderr）
  retryx --json --max-attempts 2 --delay 500ms -- false
  #   {"tool":"retryx","version":"0.3.1","command":"retryx","ok":false,...}

  # 诊断：固定 jitter 种子（必须与 --jitter 同用；同一种子多实例会削弱并发打散）
  retryx --jitter --seed 1 --max-attempts 3 --delay 200ms -- false
  #   相同种子与重试前缀的计划延迟相同；未写 --seed 时仍随机
  #   退出码透传最后一次命令退出码

退出码：
  0 成功（任一次命令退出码 0 且未触发 stderr 重试）
  透传 重试耗尽或 --fail-on-exit 命中时的最后一次命令退出码
  2 用法错误（未知 flag、缺少 --、--max-attempts < 1、非法退避策略、--seed 缺值/重复/非法/溢出或未与 --jitter 同用等）
  3 输入无效（duration 格式非法、正则编译失败）
  124 全局超时，或最后一次单次超时且重试耗尽
  127 目标命令未找到

`
