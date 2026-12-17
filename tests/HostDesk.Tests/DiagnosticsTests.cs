using HostDesk.Diagnostics;
using HostDesk.Tools;
using HostDesk.Core;
using System.IO.Compression;
using System.Text.Json;
using System.Security.Cryptography;
using Xunit;

namespace HostDesk.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public void RedactsPrivateMaterialAndConnectionStrings()
    {
        var value = Bundle.Clean("""
            visible
            Host=server;Password=sample
            Authorization: Bearer sample
            host.example.test
            -----BEGIN OPENSSH PRIVATE KEY-----
            sample
            -----END OPENSSH PRIVATE KEY-----
            more
            """,true);
        Assert.DoesNotContain("sample",value);
        Assert.DoesNotContain("example",value);
        Assert.Contains("visible",value);
        Assert.Contains("more",value);
    }

    [Fact]
    public async Task ArchiveValidatesPathsAndChecksums()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"data.zip");
            await Bundle.Save(path,new() { ["result.txt"]="text" },default);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Bundle.Save(path,new() { ["../escape.txt"]="text" },default));
            using var zip = ZipFile.OpenRead(path);
            using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            var hash = manifest.RootElement.GetProperty("files")[0].GetProperty("sha256").GetString();
            Assert.Equal(Convert.ToHexString(SHA256.HashData("text"u8)),hash);
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task ChecksUseUtf8AndCompareLines()
    {
        var hash = Convert.ToHexString(SHA256.HashData("тест"u8));
        var result = await Checks.Run("shaText","",0,"тест",hash,null,default);
        Assert.Equal("equal",result.Status);
        Assert.Equal(hash,result.Text);
        var compare = await Checks.Run("compare","",0,"a\r\nb","a\nc",null,default);
        Assert.Equal("different",compare.Status);
        Assert.Contains("2 + c",compare.Text);
    }

    [Fact]
    public void TerminalRecordingRemovesSplitControlSequencesAndPreservesSplitUtf8()
    {
        var text = new TerminalText();
        Assert.Equal("hello",text.Extract("hello\u001b[31"u8));
        Assert.Equal(" world",text.Extract("m world\u001b]8;;https://example.test"u8));
        Assert.Empty(text.Extract("\u001b"u8));
        Assert.Equal("на",text.Extract("\\на"u8));
        var letter = "ї"u8;
        Assert.Empty(text.Extract(letter[..1]));
        Assert.Equal("ї\n",text.Extract([letter[1],13,10]));
    }

    [Fact]
    public async Task CheckComparesUtf8FilesAndCanIgnoreWhitespace()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var left = Path.Combine(folder.FullName,"left.txt");
            var right = Path.Combine(folder.FullName,"right.txt");
            await File.WriteAllTextAsync(left,"first\r\n a b");
            await File.WriteAllTextAsync(right,"first\nab");
            var result = await Checks.Run("compareFiles","",0,"","",left,default,new CheckOptions(IgnoreSpaces:true,OtherFile:right));
            Assert.Equal("equal",result.Status);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void EventsAreOrderedAndStructured()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var journal = new Journal(root.FullName);
            journal.Write("connect","success");
            journal.Write("close","success");
            var lines = journal.Recent();
            Assert.Equal(2,lines.Length);
            Assert.Equal("close",JsonDocument.Parse(lines[0]).RootElement.GetProperty("operation").GetString());
        }
        finally { root.Delete(true); }
    }
}
