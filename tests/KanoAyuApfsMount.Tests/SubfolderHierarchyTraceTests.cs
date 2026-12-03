using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class SubfolderHierarchyTraceTests
{
    private readonly ITestOutputHelper _output;

    public SubfolderHierarchyTraceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TraceSubfolderParentIds()
    {
        string path = @"d:\Org_Apps\KanoAyu APFS Mount\treedump_out.txt";
        var lines = File.ReadAllLines(path);

        // ParentId -> Children
        var parentMap = new System.Collections.Generic.Dictionary<ulong, System.Collections.Generic.List<(ulong childId, string name)>>();
        // InodeId -> ParentId
        var inodeParentMap = new System.Collections.Generic.Dictionary<ulong, ulong>();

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
                    inodeParentMap[currentChild] = currentParent;
                    currentParent = 0;
                }
            }
        }

        ulong[] rootSubFolders = [147, 669015, 425908, 142, 148, 143, 144, 554057, 2805, 136, 466109, 137, 535156, 575088];

        _output.WriteLine("=== サブフォルダーの直下アイテム探索 ===");
        foreach (ulong folderId in rootSubFolders)
        {
            if (parentMap.TryGetValue(folderId, out var children))
            {
                _output.WriteLine($"\n📁 Folder Inode #{folderId} ({children.Count} children):");
                foreach (var c in children.Take(15))
                {
                    _output.WriteLine($"   -> Child #{c.childId}: \"{c.name}\"");
                }
            }
            else
            {
                _output.WriteLine($"\n📁 Folder Inode #{folderId}: parentMap に直接の子レコード無し");
            }
        }
    }
}
