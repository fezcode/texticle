<p align="center"><img src="docs/images/texticle-mark.png" width="76" height="76" alt=""></p>

<h1 align="center">Texticle</h1>

<p align="center">A native Windows text editor for notes, Markdown, and folders full of plain text.</p>

<p align="center">
  <a href="https://github.com/fezcode/texticle/releases/latest"><strong>Download for Windows x64</strong></a>
  &nbsp; · &nbsp; <a href="#keyboard-shortcuts">Keyboard shortcuts</a>
  &nbsp; · &nbsp; <a href="#build">Build from source</a>
</p>

![A dark Texticle workspace with two open tabs, harbor notes, and a Markdown outline](docs/images/workspace.png)

## A folder is a workspace

Drop a folder onto the window to open it in Explorer. Press **Ctrl+P** and type part of a name or path to find a file inside. Texticle follows changes to the folder and remembers it the next time you launch.

Each document opens in a tab. Markdown headings appear in the outline as you write. Select a heading to jump there, or press **F11** to put the sidebar and tabs away while you work.

## Find your place

Press **Ctrl+F** and start typing. Texticle brings the active match into view, highlights the word, and shows its position among the results. **Enter** advances and **Shift+Enter** goes back. Use **Ctrl+H** to replace one occurrence or all matches in the document.

![The word pier highlighted in light mode, with the Find field focused and the match count visible](docs/images/find.png)

## Make it yours

Open **Settings** with **Ctrl+,**. In **Appearance**, choose a light, dark, or system theme, pick an accent color, and adjust the acrylic transparency. In **Editor**, choose a font and size or turn on word wrap, line numbers, and spell checking. These choices apply to open documents and carry over to new ones.

## Working with files

Texticle opens UTF-8 and recognizes UTF-16 and UTF-32 by their byte-order marks. It preserves the encoding on save. In a file with mixed line endings, edits use the most common ending. The status bar shows the active document’s total lines and words alongside the cursor position, encoding, and line ending. A wrapped line keeps one line number.

If another program changes a file while you have it open, Texticle asks whether to save a copy or overwrite it. Closing a tab with unsaved edits gives you a chance to save first.

## Keyboard shortcuts

| Action | Shortcut |
| --- | --- |
| Open a file / folder workspace | Ctrl+O / Ctrl+Shift+O |
| Find a file in the workspace | Ctrl+P |
| New document / close current tab | Ctrl+N / Ctrl+W |
| Next tab / previous tab | Ctrl+Tab / Ctrl+Shift+Tab |
| Save / Save as | Ctrl+S / Ctrl+Shift+S |
| Find / replace | Ctrl+F / Ctrl+H |
| Next match / previous match | F3 / Shift+F3 |
| Go to line | Ctrl+G |
| Toggle sidebar / focus mode | Ctrl+B / F11 |
| Open Settings | Ctrl+, |

## Install

Download `Texticle-Setup-<version>.exe` from the [latest release](https://github.com/fezcode/Texticle/releases/latest) and run it on Windows x64. The installer includes the .NET and Windows App SDK runtimes.

To open plain text files in Texticle by default, go to **Settings → Editor → Choose default app**. In Windows Settings, select **.txt** and choose **Texticle**. To open just one file, right-click it in Explorer and choose **Open with → Texticle**.

## Build

Texticle uses C#, WinUI 3, and .NET 10. On Windows x64 with the .NET 10 SDK and Windows SDK installed, run it from the repository root.

```powershell
dotnet run --project Texticle.csproj
```

To open the repository itself as a workspace with this README in a tab, pass both paths to the editor.

```powershell
dotnet run --project Texticle.csproj -- . README.md
```

```powershell
.\build.ps1        # self-contained publish into dist\win-x64
.\installer.ps1    # publish + Forge installer into dist\installer
.\version.ps1      # check version consistency
```

Requires the .NET 10 SDK, and the sibling [Forge](https://github.com/fezcode/Forge)
toolkit for the installer.

## License

MIT, see [LICENSE.txt](LICENSE.txt).
