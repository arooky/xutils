namespace Kvx.Tests;

/// <summary>
/// Console 重定向是进程级共享状态。凡是调用 Program.Main 的测试类都加入本集合，避免并行互相覆盖 stdout。
/// </summary>
[CollectionDefinition("KvxConsole", DisableParallelization = true)]
public sealed class KvxConsoleCollection;
