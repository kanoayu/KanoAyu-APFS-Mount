using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class AnalyzeTreeDumpTests
{
    private readonly ITestOutputHelper _output;

    public AnalyzeTreeDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void AnalyzeAllDirRecordsInTreeDump()
    {
        string path = @"d:\Org_Apps\KanoAyu APFS Mount\treedump_out.txt";
        if (!File.Exists(path)) return;

        var lines = File.ReadAllLines(path);
        _output.WriteLine($"Total lines in dump: {lines.Length}");

        // ParentId ごとの子アイテム数を集計
        var parentChildren = new System.Collections.Generic.Dictionary<ulong, System.Collections.Generic.List<(ulong childId, string name)>>();

        ulong currentParent = 0;
        ulong currentChild = 0;

        foreach (var line in lines)
        {
            if (line.StartsWith("[DirRecord"))
            {
                var match = Regex.Match(line, @"ParentId=#(\d+),\s*ChildId=#(\d+)");
                if (match.Success)
                {
                    currentParent = ulong.Parse(match.Groups[1].Value);
                    currentChild = ulong.Parse(match.Groups[2].Value);
                }
            }
            else if (line.Contains("+12:"))
            {
                int idx = line.IndexOf("+12: \"");
                if (idx >= 0 && currentParent > 0)
                {
                    string name = line.Substring(idx + 6).TrimEnd('"');
                    if (!parentChildren.TryGetValue(currentParent, out var list))
                    {
                        list = new System.Collections.Generic.List<(ulong, string)>();
                        parentChildren[currentParent] = list;
                    }
                    list.Add((currentChild, name));
                    currentParent = 0;
                }
            }
        }

        _output.WriteLine($"\n=== ユニークな親ディレクトリ数: {parentChildren.Count} ===");
        foreach (var (parent, children) in parentChildren.OrderByDescending(kv => kv.Value.Count).Take(30))
        {
            _output.WriteLine($"\n📁 Parent Inode #{parent} ({children.Count} items):");
            foreach (var (child, name) in children.Take(10))
            {
                _output.WriteLine($"   -> Child #{child}: \"{name}\"");
            }
        }
    }
}
