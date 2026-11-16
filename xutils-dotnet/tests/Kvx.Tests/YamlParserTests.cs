using System.Text;

namespace Kvx.Tests;

public class YamlParserTests
{
    [Fact]
    public void NestedMapping_PreservesOrderDecodedTextAndParentPath()
    {
        KvDocument doc = YamlParser.Parse("root: 01\ndatabase:\n  connection:\n    host: '本地'\n    enabled: TRUE\n    ratio: 1.00\n    date: 2026-11-16\nempty: {}\n");
        Assert.Equal(["root", "database.connection.host", "database.connection.enabled", "database.connection.ratio", "database.connection.date"], doc.Keys);
        Assert.Equal(["01", "本地", "TRUE", "1.00", "2026-11-16"], doc.Entries.Select(e => e.Value));
        Assert.Equal(["", "database.connection", "database.connection", "database.connection", "database.connection"], doc.Entries.Select(e => e.Section));
        Assert.Equal([1, 4, 5, 6, 7], doc.Entries.Select(e => e.Line));
        Assert.All(doc.Entries, e => Assert.Equal(1, e.Occurrences));
    }

    [Fact]
    public void DuplicateScalar_LastValueAndLine_FirstPosition_TotalOccurrences()
    {
        KvDocument doc = YamlParser.Parse("a: first\nb: second\na: last\nsection:\n  x: one\n  y: two\n  x: three\n  x: final\n");
        Assert.Equal(["a", "b", "section.x", "section.y"], doc.Keys);
        Assert.Equal(new KvAssignment("a", "", "last", 3, 2), doc.Entries[0]);
        Assert.Equal(new KvAssignment("section.x", "section", "final", 8, 3), doc.Entries[2]);
        Assert.Equal(2, doc.DuplicateCount);
    }

    [Theory]
    [InlineData("a: 'it''s # text'\n", "it's # text")]
    [InlineData("a: \"quote\\\"\\n\\u4E2D\"\n", "quote\"\n中")]
    [InlineData("a: plain text # comment\n", "plain text")]
    [InlineData("a: |\n  first\n  second\n", "first\nsecond\n")]
    [InlineData("a: |-\n  first\n  second\n", "first\nsecond")]
    [InlineData("a: >\n  first\n  second\n", "first second\n")]
    [InlineData("a: >-\n  first\n  second\n", "first second")]
    [InlineData("a: \"null\"\n", "null")]
    [InlineData("a: 'NULL'\n", "NULL")]
    [InlineData("a: \"\"\n", "")]
    [InlineData("a: ''\n", "")]
    [InlineData("a: ~literal\n", "~literal")]
    [InlineData("a: nullish\n", "nullish")]
    [InlineData("a: |\n", "")]
    public void Scalars_AreDecodedStrings(string text, string value)
        => Assert.Equal(value, Assert.Single(YamlParser.Parse(text).Entries).Value);

    [Theory]
    [InlineData("{}")]
    [InlineData("---\n{}\n...\n")]
    [InlineData("# comment\nempty: {}\n")]
    public void EmptyMappings_AreValid(string text) => Assert.Empty(YamlParser.Parse(text).Entries);

    [Fact]
    public void FlowMappingsQuotedKeysAndCrlf_AreAccepted()
    {
        KvDocument doc = YamlParser.Parse("# note\r\n{\"root\": { _key-1: '雪', Other: false }, empty: {}}\r\n");
        Assert.Equal(["root._key-1", "root.Other"], doc.Keys);
        Assert.Equal(["雪", "false"], doc.Entries.Select(e => e.Value));
        Assert.All(doc.Entries, e => Assert.Equal(2, e.Line));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# comment\n")]
    [InlineData("---\n")]
    [InlineData("scalar\n")]
    [InlineData("null\n")]
    [InlineData("[]\n")]
    [InlineData("- a\n")]
    [InlineData("a: []\n")]
    [InlineData("a: [one, two]\n")]
    [InlineData("a:\n  - value\n")]
    [InlineData("? [a, b]\n: value\n")]
    [InlineData("? {a: b}\n: value\n")]
    [InlineData("a: &anchor text\n")]
    [InlineData("a: *anchor\n")]
    [InlineData("&anchor {a: text}\n")]
    [InlineData("&anchor a: text\n")]
    [InlineData("a: &anchor {}\n")]
    [InlineData("a: { b: &anchor value }\n")]
    [InlineData("<<: value\n")]
    [InlineData("'<<': value\n")]
    [InlineData("a: { <<: value }\n")]
    [InlineData("a: !custom text\n")]
    [InlineData("a: !!str text\n")]
    [InlineData("!!map {a: text}\n")]
    [InlineData("!!str a: text\n")]
    [InlineData("a: ! text\n")]
    [InlineData("a: !<> synthetic-secret\n")]
    [InlineData("...\n{}\n")]
    [InlineData("! {a: text}\n")]
    [InlineData("a:\n")]
    [InlineData("a: # omitted\n")]
    [InlineData("{a: }\n")]
    [InlineData("a: ~\n")]
    [InlineData("a: null\n")]
    [InlineData("a: Null\n")]
    [InlineData("a: NULL\n")]
    [InlineData("a: {}\na: {}\n")]
    [InlineData("a: {x: one}\na: {y: two}\n")]
    [InlineData("a: scalar\na: {}\n")]
    [InlineData("a: {}\na: scalar\n")]
    [InlineData("a: { b: {}, b: {} }\n")]
    [InlineData("a: one\n---\nb: two\n")]
    [InlineData("a: one\n...\n---\n{}\n")]
    [InlineData("a: {b: value\n")]
    [InlineData("a: \"unterminated\n")]
    [InlineData("a.b: value\n")]
    [InlineData("'a.b': value\n")]
    [InlineData("'': value\n")]
    [InlineData("1key: value\n")]
    [InlineData("é: value\n")]
    [InlineData("a b: value\n")]
    [InlineData("a: { 'bad.key': value }\n")]
    public void UnsupportedSyntaxAndShapes_AreInvalidInput(string text)
    {
        KvxException error = Assert.Throws<KvxException>(() => YamlParser.Parse(text));
        Assert.Equal("invalid_line", error.Code);
        Assert.Equal(ExitCodes.InvalidInput, error.ExitCode);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a:\n  b: \"secret-unclosed")]
    [InlineData("a:\n  b: !secret-tag secret-value\n")]
    [InlineData("secret.key: secret-value\n")]
    public void Diagnostics_NeverContainSourceValues(string text)
    {
        KvxException error = Assert.Throws<KvxException>(() => YamlParser.Parse(text));
        Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("invalid line", error.Message);
    }

    [Fact]
    public void ShapeDiagnostic_UsesOneBasedKeyLine()
    {
        KvxException error = Assert.Throws<KvxException>(() => YamlParser.Parse("# first\na: {}\na: {}\n"));
        Assert.Equal("invalid line 3: duplicate mapping key", error.Message);
    }

    [Fact]
    public void MappingDepth_64Accepted_65Rejected()
    {
        Assert.Single(YamlParser.Parse(AtDepth(64)).Entries);
        KvxException error = Assert.Throws<KvxException>(() => YamlParser.Parse(AtDepth(65)));
        Assert.Equal("invalid_line", error.Code);
        Assert.Contains("mapping depth exceeds 64", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeafBudget_100000Accepted_NextAssignmentRejected(bool duplicate)
    {
        string text = Leaves(100_000, duplicate);
        KvDocument doc = YamlParser.Parse(text);
        Assert.Equal(duplicate ? 1 : 100_000, doc.Count);
        if (duplicate) Assert.Equal(100_000, doc.Entries[0].Occurrences);
        KvxException error = Assert.Throws<KvxException>(() => YamlParser.Parse(text + "extra: value\n"));
        Assert.Contains("leaf assignments exceed 100000", error.Message);
    }

    [Theory]
    [InlineData("database")]
    [InlineData("database.connection")]
    [InlineData("_root.Key-1")]
    public void Section_AcceptsSegmentPaths(string section) => Assert.True(YamlParser.IsValidSection(section));

    [Theory]
    [InlineData("")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("a..b")]
    [InlineData("a.1b")]
    [InlineData("a b")]
    public void Section_RejectsInvalidSegments(string section) => Assert.False(YamlParser.IsValidSection(section));

    internal static string AtDepth(int depth)
    {
        var text = new StringBuilder();
        for (int i = 1; i < depth; i++) text.Append(' ', (i - 1) * 2).Append("level:\n");
        return text.Append(' ', (depth - 1) * 2).Append("leaf: value\n").ToString();
    }

    internal static string Leaves(int count, bool duplicate = false)
    {
        var text = new StringBuilder();
        for (int i = 0; i < count; i++) text.Append(duplicate ? "key" : "key" + i).Append(": value\n");
        return text.ToString();
    }
}
