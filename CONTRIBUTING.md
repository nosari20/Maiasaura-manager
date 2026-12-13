# Contributing

Issues and pull requests are welcome, in English or French.

## Layout

| Folder | Content |
|---|---|
| `src/Core` | Card reading and saving, the simulated player, and all texts. No Windows UI. |
| `src/App` | The WinUI 3 app. |
| `tests` | Tests of `src/Core`, with a simulated FAT card (`FakeFat`). |

Run `dotnet test tests` before opening a pull request. A change to how the card is saved needs a test: it handles people's files.

To try the app without a card, open a normal folder:

```
"dist\MAIASAURA Manager.exe" --folder C:\some\folder
```

On an NTFS disk the app then says the play order could not be confirmed. That is expected, because NTFS sorts by name.

## Add a language

1. Copy `src/Core/Texts.resx` to `src/Core/Texts.xx.resx` (`xx` is the language code) and translate the values. Keep placeholders such as `{0}`.
2. Add the code to `Language.Load` in `src/App/Language.cs`, to `BuildLanguageMenu` in `src/App/MainWindow.xaml.cs`, and to `SatelliteResourceLanguages` in `src/App/App.csproj`.
3. Run the tests: they report missing texts and placeholders.

## Release

Push a tag such as `v1.2.0`. GitHub Actions tests, builds and publishes the release.
