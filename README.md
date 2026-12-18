<p align="center"><img src="docs/images/texticle-mark.png" width="76" height="76" alt=""></p>

<h1 align="center">Texticle</h1>

<p align="center">A native Windows text editor for notes, Markdown, rich text, and folders full of plain text.</p>

<p align="center">
  <a href="https://github.com/fezcode/texticle/releases/latest"><strong>Download for Windows x64</strong></a>
  &nbsp; · &nbsp; <a href="#keyboard-shortcuts">Keyboard shortcuts</a>
  &nbsp; · &nbsp; <a href="#build">Build from source</a>
</p>

![A dark Texticle workspace with two open tabs, harbor notes, and a Markdown outline](docs/images/workspace.png)

## A folder is a workspace

Drop a folder onto the window to open it in Explorer. Press **Ctrl+P** and type part of a name or path to find a file inside. Texticle follows changes to the folder and remembers it the next time you launch.

Each document opens in a tab. Markdown headings appear in the outline as you write. Select a heading to jump there, or press **F11** to put the sidebar and tabs away while you work. Drag the edge of the sidebar to resize it; double-click the edge to reset it.

## Markdown preview

A Markdown file opens with a rendered preview beside it that follows your edits. Press **Ctrl+Shift+V** or use the preview icon in the title bar to hide or show it. The preview scrolls with the text, and the text with the preview; turn this off under **Settings → Editor**.

The preview is built to be safe with files you did not write. It draws headings, lists, tables, quotes, and code with native text controls: there is no browser engine, so HTML and scripts in a document appear as plain characters and never run. Images are not loaded from the network or from disk; the preview shows their description instead. Only `http`, `https`, and `mailto` links can be selected, and Texticle shows the full address and asks before opening one. Other link types, such as `file:` and app protocols, stay plain text.

## Rich text

An `.rtf` file opens with its formatting, ready to edit. The bar above the page sets the font, size, bold, italic, underline, strikethrough, text color, alignment, and lists. Start one from **File → New rich text document**, or use **Save as** to turn plain text into RTF and back. **Ctrl+Shift+V** pastes without formatting.

**Ctrl+click** a link to open it; Texticle shows the address and asks first.

On a dark page, text and highlight colors are adjusted so you can read them. The file keeps its own colors, and so does anything you copy.

Find, replace, change case, and insert work in rich text and leave the formatting around a change alone. Line tools, Markdown commands, Convert, and line numbers are for plain text and are turned off. **Ctrl++** and **Ctrl+−** zoom the view without changing the document. Switching between light and dark clears the undo history of rich text documents.

Texticle keeps text, formatting, links, pictures, simple tables, page size, and margins. It cannot keep headers, footers, footnotes, comments, or named styles. If a file has any of these, Texticle lists them before it first overwrites the file and offers to save a copy. Automatic saving starts after you have saved an RTF file once yourself. A damaged RTF file opens as source.

## Paper, rain, and snow

Turn on **Notepad paper** from the title bar or the **View** menu for a cream page with a rule under every row and a margin line. The rules follow wrapped lines and your line height.

**Rain** and **Snow** fall softly behind the text, in three layers of depth. They run on the graphics card, stay off when Windows animations are turned off, and are remembered between launches.

## Ambient sound

Press play at the foot of the sidebar to hear rain, snow, wind, and a distant city behind your writing. The chevron beside it opens the mix: a level for each sound and an overall volume. Play always resumes your last mix, which is remembered between launches; **View › Ambient sound** toggles it too.

Every sound is generated as it plays, with no recordings, so it never repeats: hundreds of separate raindrops a second, gusts that rise and fall, snow sliding off a branch, and cars that pass from one ear to the other. Pausing fades out and then releases the sound device, so Texticle never holds it while it is quiet.

## Find your place

Press **Ctrl+F** and start typing. Texticle brings the active match into view, highlights the word, and shows its position among the results. **Enter** advances and **Shift+Enter** goes back. Use **Ctrl+H** to replace one occurrence or all matches in the document.

The three buttons beside the Find field match case (**Alt+C**), whole words (**Alt+W**), and regular expressions (**Alt+R**). In a regular expression, `^` and `$` match the start and end of each line, and the replacement can use groups such as `$1`, plus `\n` and `\t`. **Ctrl+F3** searches for the word under the caret.

![The word pier highlighted in light mode, with the Find field focused and the match count visible](docs/images/find.png)

## Shape the text

The **Lines** menu works on the selected lines, or on the whole document when nothing is selected: sort (A to Z, Z to A, natural, by length, reversed, shuffled), remove duplicate or blank lines, number lines, trim or collapse whitespace, convert tabs and spaces, and wrap paragraphs at 80, 100, or 120 columns. It also duplicates, moves, joins, deletes, indents, and comments lines.

The **Text** menu works on the selection, or on the word under the caret: change case (including camelCase, snake_case, and kebab-case), surround with brackets or quotes, and apply Markdown formatting such as bold, links, headings, lists, and task items. **Convert** formats or minifies JSON and encodes or decodes Base64, URLs, and HTML. **Document statistics** counts characters, words, sentences, and paragraphs for the document and the selection.

**Edit → Insert** adds the date, time, a GUID, the file name, or filler text. **Enter** keeps the indentation of the line above and continues a list in Markdown and plain text files. **Tab** and **Shift+Tab** indent and outdent the selected lines.

## Make it yours

Open **Settings** with **Ctrl+,**. In **Appearance**, choose a light, dark, or system theme, pick an accent color, and adjust the acrylic transparency. In **Editor**, choose a font, size, weight, and line height, choose whether **Tab** inserts a tab or spaces, or turn on word wrap, line numbers, spell checking, and automatic saving. These choices apply to open documents and carry over to new ones. Preferences are stored in `%APPDATA%\fezcode\Texticle`.

## Working with files

Texticle opens UTF-8 and recognizes UTF-16 and UTF-32 by their byte-order marks. A file that is none of these opens as Windows-1252. It preserves the encoding on save. In a file with mixed line endings, edits use the most common ending. The status bar shows the cursor position, the size of the selection, and the document’s lines, words, and characters. Select the indentation, encoding, or line-ending button there to change it for the next save. A wrapped line keeps one line number.

Texticle reopens the files you had open last time and lists recent files under **File → Open recent**. **Ctrl+Shift+T** reopens the tab you just closed. Right-click a tab to close the others, copy its path, or show it in File Explorer; middle-click closes it.

If another program changes a file you have not edited, Texticle reloads it when you return to the window. If you have unsaved edits, it asks whether to save a copy or overwrite the file. Closing a tab with unsaved edits gives you a chance to save first.

## Keyboard shortcuts

| Action | Shortcut |
| --- | --- |
| Open a file / folder workspace | Ctrl+O / Ctrl+Shift+O |
| Find a file in the workspace | Ctrl+P |
| New document / close current tab | Ctrl+N / Ctrl+W |
| New window / reopen closed tab | Ctrl+Shift+N / Ctrl+Shift+T |
| Next tab / previous tab | Ctrl+Tab / Ctrl+Shift+Tab |
| Save / Save as | Ctrl+S / Ctrl+Shift+S |
| Find / replace | Ctrl+F / Ctrl+H |
| Next match / previous match | F3 / Shift+F3 |
| Find the word under the caret | Ctrl+F3 |
| Go to line / matching bracket | Ctrl+G / Ctrl+Shift+\ |
| Duplicate line or selection | Ctrl+D |
| Move lines up / down | Alt+Up / Alt+Down |
| Delete lines / join lines | Ctrl+Shift+K / Ctrl+J |
| Insert line below / above | Ctrl+Enter / Ctrl+Shift+Enter |
| Indent / outdent lines | Tab or Ctrl+] / Shift+Tab or Ctrl+[ |
| Toggle comment | Ctrl+/ |
| Select line / select word | Ctrl+L / Alt+W |
| Uppercase / lowercase | Ctrl+Shift+U / Ctrl+U |
| Rich text: bold / italic / underline | Ctrl+B / Ctrl+I / Ctrl+U |
| Rich text: paste without formatting | Ctrl+Shift+V |
| Markdown: bold / italic / inline code / link | Ctrl+Shift+B / Ctrl+I / Ctrl+` / Ctrl+K |
| Heading 1, 2, 3 | Ctrl+1 / Ctrl+2 / Ctrl+3 |
| Insert date and time | F5 |
| Word wrap | Alt+Z |
| Text size up / down / reset | Ctrl++ / Ctrl+− / Ctrl+0 |
| Toggle sidebar / focus mode | Ctrl+B / F11 |
| Markdown preview | Ctrl+Shift+V |
| Open Settings | Ctrl+, |

## Menus and Hisashi

The icons beside the window buttons find text, turn on notepad paper, the Markdown preview, rain, and snow, show information about Texticle, open Settings, and create, open, and save files.

When [Hisashi](https://github.com/fezcode/Hisashi) is running, Texticle publishes its menus to Hisashi’s menu bar over the hoswl protocol, and a command chosen there runs in the Texticle window. Texticle then hides its own menu bar; turn that off under **Settings → Editor → Hide the menu bar while Hisashi shows it**. Turn off the Hisashi menus entirely under **Menus in the Hisashi menu bar**.

While the menus are in the window, press **Alt** on its own to hide or show the menu bar.

## Install

Download `Texticle-Setup-<version>.exe` from the [latest release](https://github.com/fezcode/Texticle/releases/latest) and run it on Windows x64. The installer includes the .NET and Windows App SDK runtimes.

To open plain text files in Texticle by default, go to **Settings → Editor → Choose default app**. In Windows Settings, select **.txt** or **.rtf** and choose **Texticle**. To open just one file, right-click it in Explorer and choose **Open with → Texticle**.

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

MIT, see [LICENSE.txt](LICENSE.txt). Sound output uses [NAudio](https://github.com/naudio/NAudio) (MIT).
