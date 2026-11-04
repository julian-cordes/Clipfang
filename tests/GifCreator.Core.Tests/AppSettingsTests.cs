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

    [Fact]
    public void Mouse_setting_survives_save_and_load()
    {
        new AppSettings { DrawMouse = false }.Save(File_);

        Assert.False(AppSettings.Load(File_).DrawMouse);
    }

    [Fact]
    public void Settings_from_before_the_mouse_option_keep_the_pointer_on()
    {
        File.WriteAllText(File_, """{ "LastRegion": { "X": 186, "Y": 206, "Width": 640, "Height": 360 }, "FfmpegPath": null }""");

        var settings = AppSettings.Load(File_);

        Assert.True(settings.DrawMouse);
        Assert.Equal(new PixelRect(186, 206, 640, 360), settings.LastRegion);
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
