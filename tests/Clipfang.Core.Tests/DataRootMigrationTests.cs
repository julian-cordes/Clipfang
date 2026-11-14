using Clipfang.Core;

namespace Clipfang.Core.Tests;

/// <summary>Übernahme des Datenordners aus der Zeit vor der Umbenennung (GifCreator → Clipfang).</summary>
public sealed class DataRootMigrationTests : IDisposable
{
    private readonly string _local = Directory.CreateTempSubdirectory("clipfang-local-").FullName;

    private string Legacy => Path.Combine(_local, "GifCreator");
    private string Current => Path.Combine(_local, "Clipfang");

    public void Dispose() => Directory.Delete(_local, recursive: true);

    [Fact]
    public void Legacy_folder_is_moved_with_its_content()
    {
        Directory.CreateDirectory(Path.Combine(Legacy, "sessions", "a"));
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{}");

        Assert.Equal(Current, AppPaths.ResolveDataRoot(null, _local));
        Assert.False(Directory.Exists(Legacy));
        Assert.True(File.Exists(Path.Combine(Current, "settings.json")));
        Assert.True(Directory.Exists(Path.Combine(Current, "sessions", "a")));
    }

    [Fact]
    public void Nothing_moves_when_both_folders_exist()
    {
        Directory.CreateDirectory(Legacy);
        Directory.CreateDirectory(Current);

        Assert.Equal(Current, AppPaths.ResolveDataRoot(null, _local));
        Assert.True(Directory.Exists(Legacy));
    }

    [Fact]
    public void Without_any_folder_the_new_path_is_used()
    {
        Assert.Equal(Current, AppPaths.ResolveDataRoot(null, _local));
        Assert.False(Directory.Exists(Current));
    }

    [Fact]
    public void Redirected_data_dir_never_touches_the_legacy_folder()
    {
        Directory.CreateDirectory(Legacy);

        Assert.Equal("D:\\t", AppPaths.ResolveDataRoot("D:\\t", _local));
        Assert.True(Directory.Exists(Legacy));
        Assert.False(Directory.Exists(Current));
    }

    [Fact]
    public void Locked_legacy_folder_stays_in_use_until_the_next_start()
    {
        Directory.CreateDirectory(Legacy);
        using (File.Open(Path.Combine(Legacy, ".lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(Legacy, AppPaths.ResolveDataRoot(null, _local));

        Assert.False(Directory.Exists(Current));
        Assert.Equal(Current, AppPaths.ResolveDataRoot(null, _local));
    }
}
