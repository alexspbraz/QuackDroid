# Translating QuackDroid

A translation is one file, `src/Languages/<tag>.json`, such as `pt-PT.json`, `de.json` or `zh-CN.json` (a Windows language tag).

1. Copy `src/Languages/template.json` to `%LOCALAPPDATA%\QuackDroid\Languages\<tag>.json`. You can try it there with a released app, without building.
2. Put the language's own name in `_language` (for example `Português (Portugal)`), then fill in the values. Anything left empty stays English.
3. Start the app, choose your language in Settings and start it again.
4. Move the finished file to `src/Languages/` in the repository and open a pull request with just that file.

Rules:

- Change only the values, never the English keys.
- Keep every placeholder (`{0}`, `{1}`); you may move them. A text whose placeholders differ from the English is shown in English.
- `_` marks the letter used with Alt, as in `Pairing _code`. Put it before a letter of your word.
- "1 item" and "{0} items" are separate texts for one and for many.
- Buttons quoted in a sentence, such as “Only changed”, should match your translation of the button.

To check a file in the repository (no device needed):

```
dotnet build src -c Release
Start-Process src\bin\Release\net10.0-windows\QuackDroid.exe -ArgumentList '--selftest', "`"$PWD\selftest.log`"" -Wait
Get-Content selftest.log
```

It must end with `PASS`.

## Changing texts in the code

Wrap new text in `L.T("…")` or `L.N(count, "1 …", "{0} …")`, and in XAML in `{local:T '…'}`. The self-test then fails and writes the new template next to its log (`selftest.log.template.json`): copy it over `src/Languages/template.json` and build again.
