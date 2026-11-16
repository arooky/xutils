using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Kvx;

internal static class YamlParser
{
    internal const int MaxDepth = 64;
    internal const int MaxLeaves = 100_000;

    internal static bool IsValidSection(string section)
        => section.Split('.').All(TomlParser.IsValidName);

    internal static KvDocument Parse(ReadOnlySpan<char> text)
    {
        using var reader = new StringReader(text.ToString());
        var parser = new Parser(reader);
        try
        {
            parser.Consume<StreamStart>();
            if (!parser.Accept<DocumentStart>(out _))
            {
                throw Invalid(parser.Current, "expected one mapping document");
            }

            parser.Consume<DocumentStart>();
            if (!parser.Accept<MappingStart>(out _))
            {
                throw Invalid(parser.Current, "root must be a mapping");
            }

            var entries = new List<KvAssignment>();
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            int leaves = 0;
            ReadMapping(parser, "", 1, entries, positions, ref leaves);
            parser.Consume<DocumentEnd>();
            if (!parser.Accept<StreamEnd>(out _))
            {
                throw Invalid(parser.Current, "multiple documents are not supported");
            }

            parser.Consume<StreamEnd>();
            return new KvDocument([.. entries]);
        }
        catch (YamlException e)
        {
            // 第三方语法诊断可能含原始标量，不能透传。
            throw KvxException.InvalidLine(checked((int)e.Start.Line), "invalid YAML syntax");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // YamlDotNet 的空 tag 与异常文档终止符也会抛非 YamlException。
            throw Invalid(parser.Current, "invalid YAML syntax");
        }
    }

    private static void ReadMapping(
        IParser parser, string section, int depth,
        List<KvAssignment> entries, Dictionary<string, int> positions, ref int leaves)
    {
        if (depth > MaxDepth)
        {
            throw Invalid(parser.Current, "mapping depth exceeds 64");
        }

        RejectProperties(parser.Current);
        parser.Consume<MappingStart>();
        var shapes = new Dictionary<string, bool>(StringComparer.Ordinal);
        while (!parser.Accept<MappingEnd>(out _))
        {
            RejectProperties(parser.Current);
            if (!parser.Accept<Scalar>(out Scalar? key))
            {
                throw Invalid(parser.Current, "complex keys are not supported");
            }

            if (!TomlParser.IsValidName(key.Value))
            {
                throw Invalid(key, key.Value == "<<" ? "merge keys are not supported" : "invalid key segment");
            }

            parser.Consume<Scalar>();
            RejectProperties(parser.Current);
            string qualified = KvParser.Qualify(section, key.Value);
            bool mapping = parser.Accept<MappingStart>(out _);
            if (shapes.TryGetValue(key.Value, out bool previousMapping) && (mapping || previousMapping))
            {
                throw Invalid(key, previousMapping == mapping
                    ? "duplicate mapping key" : "scalar and mapping shapes conflict");
            }

            shapes[key.Value] = mapping;
            if (mapping)
            {
                ReadMapping(parser, qualified, depth + 1, entries, positions, ref leaves);
                continue;
            }

            if (!parser.Accept<Scalar>(out Scalar? value))
            {
                throw Invalid(parser.Current, "only mappings and scalar leaves are supported");
            }

            if (value.Style == ScalarStyle.Plain && value.Value is "" or "~" or "null" or "Null" or "NULL")
            {
                throw Invalid(value, "null or omitted values are not supported");
            }

            if (++leaves > MaxLeaves)
            {
                throw Invalid(key, "leaf assignments exceed 100000");
            }

            if (positions.TryGetValue(qualified, out int position))
            {
                entries[position] = new KvAssignment(qualified, section, value.Value, checked((int)key.Start.Line),
                    entries[position].Occurrences + 1);
            }
            else
            {
                positions.Add(qualified, entries.Count);
                entries.Add(new KvAssignment(qualified, section, value.Value, checked((int)key.Start.Line), 1));
            }

            parser.Consume<Scalar>();
        }

        parser.Consume<MappingEnd>();
    }

    private static void RejectProperties(ParsingEvent? current)
    {
        if (current is AnchorAlias)
        {
            throw Invalid(current, "aliases are not supported");
        }

        if (current is NodeEvent node && (!node.Anchor.IsEmpty || !node.Tag.IsEmpty))
        {
            throw Invalid(current, "anchors and explicit tags are not supported");
        }
    }

    private static KvxException Invalid(ParsingEvent? current, string reason)
        => KvxException.InvalidLine(checked((int)(current?.Start.Line ?? 1)), reason);
}
