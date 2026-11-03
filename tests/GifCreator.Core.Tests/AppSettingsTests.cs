using GifCreator.Core.Capture;

namespace GifCreator.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gifcreator-settings-").FullName;
    private string File_ => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Region_survives_save_and_load_including_negative_coordinates()
    {
        new AppSettings { LastRegion = new PixelRect(2000, -40, 400, 300) }.Save(File_);

        Assert.Equal(new PixelRect(2000, -40, 400, 300), AppSettings.Load(File_).LastRegion);
    }

    [Fact]
    public void Calculated_values_are_not_written_to_the_file()
    {
        new AppSettings { LastRegion = new PixelRect(1, 2, 3, 4) }.Save(File_);

        Assert.DoesNotContain("Area", File.ReadAllText(File_));
    }

    [Theory]
    [InlineData("{ kaputt")]
    [InlineData("")]
    public void Damaged_file_gives_defaults(string content)
    {
        File.WriteAllText(File_, content);

        Assert.Null(AppSettings.Load(File_).LastRegion);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        Assert.Null(AppSettings.Load(Path.Combine(_dir, "fehlt.json")).LastRegion);
    }
}
