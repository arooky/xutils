using Xunit;

// 测试类共享进程 cwd；并行启动的长寿命子进程会继承另一个类的临时 cwd，阻止 Windows 清理。
// 统一串行执行，不改变断言、有效负例或产品逻辑。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
