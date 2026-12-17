using System.IO;
using MacDock.Core;
using Xunit;

namespace MacDock.Tests;

public sealed class NewFileServiceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "macdock-newfile-" + Guid.NewGuid().ToString("N"));
    public NewFileServiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData("notes", ".txt", "notes.txt")]
    [InlineData("notes.txt", ".txt", "notes.txt")]
    [InlineData("NOTES.TXT", ".txt", "NOTES.TXT")]
    [InlineData("notes.md", ".md", "notes.md")]
    [InlineData("Makefile", "", "Makefile")]
    public void Extension_is_normalized_without_duplicating(string name, string ext, string expected)
        => Assert.Equal(expected, NewFileService.WithExtension(NewFileService.ValidateName(name), ext));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("bad/name.txt")]
    [InlineData("bad\\name.txt")]
    [InlineData("a:b.txt")]
    [InlineData("trailing.")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    public void Invalid_names_are_rejected(string name)
        => Assert.Throws<NewFileException>(() => NewFileService.ValidateName(name));

    [Fact]
    public void Creates_empty_file_with_utf8_friendly_name()
    {
        string path = NewFileService.Create(_dir, "会议纪要", ".md");
        Assert.Equal(Path.Combine(_dir, "会议纪要.md"), path);
        Assert.True(File.Exists(path));
        Assert.Equal(0, new FileInfo(path).Length);
    }

    [Fact]
    public void Never_overwrites_existing_file()
    {
        string path = Path.Combine(_dir, "keep.txt");
        File.WriteAllText(path, "original");
        var ex = Assert.Throws<NewFileException>(() => NewFileService.Create(_dir, "keep", ".txt"));
        Assert.Contains("已存在", ex.Message);
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Fact]
    public void Creates_empty_folder_and_refuses_duplicate_or_file_collision()
    {
        string dir = NewFileService.CreateFolder(_dir, "新建文件夹");
        Assert.Equal(Path.Combine(_dir, "新建文件夹"), dir);
        Assert.True(Directory.Exists(dir));
        Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        Assert.Contains("已存在", Assert.Throws<NewFileException>(() => NewFileService.CreateFolder(_dir, "新建文件夹")).Message);
        File.WriteAllText(Path.Combine(_dir, "same.txt"), "x");
        Assert.Contains("已存在", Assert.Throws<NewFileException>(() => NewFileService.CreateFolder(_dir, "same.txt")).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("sub/name")]
    [InlineData("CON")]
    [InlineData("bad:name")]
    public void Invalid_folder_names_are_rejected(string name)
        => Assert.Throws<NewFileException>(() => NewFileService.CreateFolder(_dir, name));

    [Fact]
    public void Rejects_missing_folder_and_path_traversal()
    {
        Assert.Throws<NewFileException>(() => NewFileService.Create(Path.Combine(_dir, "missing"), "a", ".txt"));
        Assert.Throws<NewFileException>(() => NewFileService.Create(_dir, "../escape", ".txt"));
    }
}
