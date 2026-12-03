using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class FindExactRootInodeTests
{
    private readonly ITestOutputHelper _output;

    public FindExactRootInodeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void FindRootParentId()
    {
        string path = @"d:\Org_Apps\KanoAyu APFS Mount\treedump_out.txt";
        var lines = File.ReadAllLines(path);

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
                    if (name.Contains("NAI") || name.Contains("Draw Things") || name == "画像" || name == "Temp")
                    {
                        _output.WriteLine($"*** USER ROOT DIRECTORY INODE ID: #{currentParent} -> Found \"{name}\" (Child #{currentChild}) ***");
                    }
                    currentParent = 0;
                }
            }
        }
    }
}
