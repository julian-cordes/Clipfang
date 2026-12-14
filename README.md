# Clipfang

Bildschirmrecorder für Windows. Eine Aufnahme landet zuerst in einer Masterdatei in voller Qualität. Schnitt, Format, Bildrate und Größe legst du erst danach fest, aus einer Aufnahme können also GIF und MP4 entstehen.

Die Oberfläche ist auf Deutsch.

## Funktionen

- **Aufnahmebereich:** frei ziehbarer Rahmen, ganzer Monitor oder ein Fenster per Klick, mit Größenvorgaben
- **Steuerung:** globale, änderbare Tastenkürzel, Countdown 3-2-1 (mit Esc abbrechbar), Pause und Fortsetzen. Während einer Pause läuft der Ton weiter und wird beim Stopp herausgeschnitten.
- **Ton:** Systemton und Mikrofon getrennt zuschaltbar, mit Geräteauswahl und Pegelanzeige
- **Vorschau und Schnitt:** Anfang und Ende bildgenau einstellen, Ton in der Vorschau zuschaltbar
- **Export als GIF oder MP4:** Bildrate, Breite und Qualität einstellbar, Größenschätzung vorab, Fortschritt in Prozent und Abbruch
- **Beim MP4:** Lautstärke je Tonspur und Ton-Versatz
- **Klick-Markierung:** auf Wunsch beim Export eingeblendete Ringe an jeder Klickstelle
- **Schutz und Aufräumen:** Warnung bei wenig Speicherplatz, Aufnahmen älter als 1 Tag werden beim Start entfernt, nicht exportierte mit Hinweis. Die Frist lässt sich mit `KeepSessionDays` in `settings.json` ändern. Exportierte Dateien bleiben davon unberührt.

## Installation

Voraussetzungen:

- Windows 10 (Version 2004 oder neuer) oder Windows 11. Entwickelt und getestet wird unter Windows 11. Auf N-Editionen braucht die Vorschau das Media Feature Pack.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **ffmpeg und ffprobe müssen selbst installiert werden und im `PATH` liegen.** Die App bringt sie nicht mit und startet ohne sie keine Aufnahme:

  ```powershell
  winget install Gyan.FFmpeg
  ```

  Danach ein neues Terminal öffnen, damit der `PATH` aktuell ist. Mit `ffmpeg -version` lässt sich die Installation prüfen. Fehlt dem gefundenen ffmpeg ein benötigter Filter wie `ddagrab`, meldet die App das beim Start.

Repository klonen und starten:

```powershell
git clone https://github.com/julian-cordes/Clipfang.git
cd Clipfang
dotnet run --project src\Clipfang.App
```

Oder als einzelne `.exe` bauen (.NET muss dann auf dem Zielrechner nicht installiert sein, ffmpeg weiterhin schon):

```powershell
dotnet publish src\Clipfang.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Setup bauen (Installation pro Benutzer, braucht Inno Setup 6: `winget install -e --id JRSoftware.InnoSetup --scope user`):

```powershell
.\installer\build.ps1
```

Das Setup landet in `dist\Clipfang-Setup-<Version>.exe`. Es ist nicht signiert, Windows SmartScreen warnt deshalb beim ersten Start. Der Datenordner bleibt beim Deinstallieren erhalten.

## Benutzung

1. Rahmen platzieren oder unter **Quelle** einen Monitor oder ein Fenster wählen.
2. Bei Bedarf Systemton oder Mikrofon anhaken.
3. **Aufnehmen** oder Strg+Umschalt+F9, nach dem Countdown läuft die Aufnahme. Strg+Umschalt+F10 pausiert und setzt fort, Strg+Umschalt+F9 beendet. Die Kürzel lassen sich im Hauptfenster ändern.
4. Im Fenster **Vorschau und Export** zuschneiden, Format wählen und exportieren.

Aufnahmen und Einstellungen liegen unverschlüsselt unter `%LOCALAPPDATA%\Clipfang`. Die Masterdateien sind verlustfrei und können groß werden. Mit einer AMD-Grafikkarte sind sie in 4:2:0 und nahezu verlustfrei, weil dieser Encoder kein verlustfreies 4:4:4 kann.

Eigene Fenster der App erscheinen nicht in der Aufnahme.

## Entwicklung

```powershell
dotnet build Clipfang.sln
dotnet test Clipfang.sln
```

Die Tests rufen ffmpeg und ffprobe echt auf, beide müssen also installiert sein.

Mit der Umgebungsvariable `CLIPFANG_DATA_DIR` nutzt die App einen anderen Datenordner, zum Beispiel für Testläufe.

## Lizenz

[MIT](LICENSE)

Verwendete Bibliotheken: [NAudio](https://github.com/naudio/NAudio) und [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows), beide unter MIT-Lizenz. ffmpeg ist nicht Teil dieses Projekts und unterliegt seiner eigenen Lizenz.
