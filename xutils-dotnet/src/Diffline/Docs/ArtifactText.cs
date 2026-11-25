namespace Diffline;
internal static class ArtifactText
{
 internal static string Normalize(string text)=>text.ReplaceLineEndings("\n").TrimEnd('\n')+"\n";
 internal static void Write(string text)=>Console.Write(Normalize(text));
}
