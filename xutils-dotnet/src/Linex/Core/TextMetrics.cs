namespace Linex;

/// <summary>
/// 一次成功解码的文本量度（设计文档 §2.2）。三个数都是非负 Int64。
/// <see cref="Bytes"/> 含前导 BOM 与换行；<see cref="Scalars"/> 不含唯一前导 BOM；
/// <see cref="Words"/> 按空白切分，不是自然语言分词。
/// </summary>
internal sealed record TextMetrics(long Bytes, long Scalars, long Words);
