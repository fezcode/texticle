# Texticle working and release flows

Texticle is a WinUI 3 text editor (C# / .NET 10 / Windows App SDK 1.8), published
unpackaged and self-contained for `win-x64`, and installed with Forge
(the sibling `../Forge` project). It is listed in Airlift (`properties.piml`
holds `(airlift) true`).

## Commit messages

Use a normal commit title and body. For multiline messages write a temporary
UTF-8 file and use `git commit -F <file>`; PowerShell 5.1 can split inline quoted
messages. Verify the commit landed before tagging.

## Version sources of truth

`Texticle.csproj` `<Version>` is the single source of truth; the assembly is
stamped from it. `forge.toml` `[app] version` cannot read the assembly, so
`version.ps1` keeps it in step:

```powershell
.\version.ps1                  # report every location + consistency
.\version.ps1 -RequireBuild    # also check the published dist/win-x64 binary
.\version.ps1 -Bump patch      # 0.1.0 -> 0.1.1 everywhere, then verify
.\version.ps1 -Set 0.2.0
```

Edit versions through the script, never by hand.

## Self-contained WinUI 3

`WindowsAppSDKSelfContained=true` plus `--self-contained` ship the .NET runtime
and the Windows App SDK runtime inside the publish folder, so users need neither
installed. `WindowsPackageType=None` keeps it unpackaged (no MSIX). It cannot be
a single-file build: publish with `PublishSingleFile=false` and keep the whole
folder (`*.pri`, `*.xbf`, runtime DLLs) together. `build.ps1` fails if
`Texticle.pri`, the compiled XAML or `Assets\Texticle.ico` is missing.

`nuget.config` clears machine-wide package sources and uses nuget.org only, so a
broken global source cannot break restore.

## RELEASE workflow

Only an explicit request to **RELEASE** triggers this. Ordinary fixes and builds
do not imply a version bump, commit, push, tag, or GitHub release. Stop and report
any failure before the next step.

1. `.\version.ps1 -Bump patch` (default) or `-Set x.y.z`. Run `.\version.ps1` to verify.
2. `.\installer.ps1` publishes `dist/win-x64`, verifies the published binary's
   version (`version.ps1 -RequireBuild`), validates `forge.toml` and writes
   `dist/installer/Texticle-Setup-<version>.exe`. Forge needs
   `../Forge/build/forge.exe` (`gobake build` in Forge). Surface the Setup path and
   launch it for the user to install and test. Honor any test gate.
3. Review and commit the intended changes. Record the commit hash.
4. Push to `origin main` (`https://github.com/fezcode/Texticle`). Inspect
   `git remote -v` first; never force-push.
5. Tag `vX.Y.Z` on the verified commit, push the tag, and
   `gh release create vX.Y.Z dist/installer/Texticle-Setup-X.Y.Z.exe --title "Texticle vX.Y.Z" --notes-file <file>`.
   Notes start with `## Texticle vX.Y.Z`, then `### ✨ <feature>` sections.
   Attach only the matching installer: Airlift resolves `Texticle-Setup-<version>.exe`.
   Verify the published asset.

Publishing the release fires `.github/workflows/airlift.yml`, which tells
`fezcode/Airlift` to rebuild its release index. It needs the
`AIRLIFT_DISPATCH_TOKEN` secret (set from the Airlift repo with
`scripts/set-notify-token.ps1 -Repository fezcode/Texticle`). GitHub runs the
workflow from the tagged commit, so tag a commit that already contains it.

## Build maintenance

- Never clean all of `dist`; `build.ps1` only replaces `dist/<rid>`, and old
  installers stay in `dist/installer`.
- Preferences live in `%APPDATA%\fezcode\Texticle`; the uninstaller keeps them unless
  the user chooses to remove settings.
- Keep the Forge ID `com.fezcode.texticle` stable.
