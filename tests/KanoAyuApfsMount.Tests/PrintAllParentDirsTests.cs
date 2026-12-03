using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class PrintAllParentDirsTests
{
    private readonly ITestOutputHelper _output;

    public PrintAllParentDirsTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void PrintAllDiscoveredParents()
    {
        string path = @"d:\Org_Apps\KanoAyu APFS Mount\treedump_out.txt";
        var lines = File.ReadAllLines(path);

        var parentMap = new System.Collections.Generic.Dictionary<ulong, System.Collections.Generic.List<(ulong childId, string name)>>();
        var childNameMap = new System.Collections.Generic.Dictionary<ulong, string>();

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
                    if (!parentMap.TryGetValue(currentParent, out var list))
                    {
                        list = new System.Collections.Generic.List<(ulong, string)>();
                        parentMap[currentParent] = list;
                    }
                    list.Add((currentChild, name));
                    childNameMap[currentChild] = name;
                    currentParent = 0;
                }
            }
        }

        _output.WriteLine($"=== 発見された全親ディレクトリ一覧 ({parentMap.Count} 個) ===");
        foreach (var (parent, children) in parentMap.OrderByDescending(kv => kv.Value.Count))
        {
            string parentName = childNameMap.TryGetValue(parent, out var n) ? $"\"{n}\"" : "（名前未解決）";
            _output.WriteLine($"📁 Inode #{parent} {parentName} -> {children.Count} children");
            foreach (var c in children.Take(5))
            {
                _output.WriteLine($"     * #{c.childId}: \"{c.name}\"");
            }
        }
    }
}
