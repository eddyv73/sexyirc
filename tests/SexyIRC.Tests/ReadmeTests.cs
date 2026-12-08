using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class ReadmeTests
{
    static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    // The first cell of every "| `…` |" row between the commands header and the next "## " header.
    static List<string> CommandRows(string file, string header)
    {
        var lines = File.ReadAllLines(Path.Combine(Repo(), file));
        int start = Array.IndexOf(lines, header);
        Assert.True(start >= 0, $"{file}: falta {header}");
        var rows = new List<string>();
        for (int i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            if (!lines[i].StartsWith("| `", StringComparison.Ordinal)) continue;
            int end = lines[i].IndexOf("` |", 3, StringComparison.Ordinal);
            rows.Add(end < 0 ? lines[i] : lines[i][3..end]);
        }
        return rows;
    }

    [Theory]
    [InlineData("README.md", "## Commands")]
    [InlineData("README.es.md", "## Comandos")]
    public void CommandsTable_IsTheCatalog_InOrder_WithPipesEscaped(string file, string header)
    {
        var expected = CommandCatalog.All.Select(c => c.Usage.Replace("|", "\\|")).ToList();
        Assert.Equal(expected, CommandRows(file, header));
    }

    [Fact]
    public void SpanishMsgRow_SaysOneTargetOnly() =>
        Assert.Contains("| `/msg destino texto` | mensaje privado (un solo destino) |",
            File.ReadAllLines(Path.Combine(Repo(), "README.es.md")));

    [Theory]
    [InlineData("README.md", "DCC shows your IP address")]
    [InlineData("README.es.md", "DCC muestra tu dirección IP")]
    public void Readme_WarnsThatDccShowsYourIp(string file, string phrase) =>
        Assert.Contains(phrase, File.ReadAllText(Path.Combine(Repo(), file)), StringComparison.Ordinal);
}
