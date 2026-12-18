---
name: release
description: Cut and publish a Brante Access release end to end - set the version, write the release notes in every Loadstone manifest language, build BranteAccess-<version>.zip on Windows, generate and validate loadstone-release.json on the Mac, commit, tag, push, publish the GitHub release with both files, and confirm both assets are live. Also covers attaching a missing loadstone-release.json to an already published release. Use when asked to release version X.Y.Z. Not for rebuilding the zip without publishing; that is package.ps1 directly.
argument-hint: <version>
---

# Release Brante Access

The argument is the new version as plain `X.Y.Z` (strip a leading `v` if one was typed). The git tag is `v<version>`, the zip is `BranteAccess-<version>.zip`, the release title is `Brante Access <version>`. Work through the phases in order. Nothing before Phase 5 is public, so a failure there just stops: report it, publish nothing.

Where things run:

- The zip is built on Windows (it compiles against the game's Managed dlls). From the Mac, run Windows steps in the VM with `vmps` from the repo root (the `parallels` skill; note the VM state first and restore it afterwards). The repo folder is shared, so the zip lands in the same `artifacts/` on both sides.
- `loadstone-release.json` is generated on the Mac by `package-loadstone.sh`, which needs the Loadstone checkout beside this repo (`../loadstone`) or at `LOADSTONE_DIR`, plus `cargo` and `python3`.
- `gh` is authenticated on the Mac; publish from there.

Players install through the Loadstone mod manager, which reads the latest GitHub release's `loadstone-release.json` and downloads the zip it names. A release without that file cannot be installed through Loadstone, and because Loadstone looks at the latest release, every new mod install breaks until it is attached. Both files ship on every release.

## Phase 0 - preconditions

Stop and report if any of these fail:

1. The version matches `^\d+\.\d+\.\d+$`. Loadstone compares release tags by semver.
2. The version is strictly greater than the newest `v*` tag (`git tag --list 'v*' --sort=-v:refname | head -1`), and tag `v<version>` exists neither locally nor on origin (`git ls-remote --tags origin v<version>`).
3. On `main`, working tree clean, not behind `origin/main` (`git fetch origin` first).
4. `gh auth status` succeeds on the Mac.
5. The Loadstone checkout exists (`../loadstone/Cargo.toml`, or `$LOADSTONE_DIR/Cargo.toml`).

The game may stay running: the Release build that packaging does never deploys into the game.

## Phase 1 - version

The single version source is `public const string Version = "X.Y.Z";` in `src/BranteAccess/Plugin.cs`. It feeds the `BepInPlugin` attribute, the spoken startup line, and `scripts/package.proj`, which names the zip from it. Set it to the target version. It may already hold the target: the constant is sometimes bumped right after a fix and released later (1.2.1 was bumped in commit 60785df and not released with it). If so, leave it. Edit nothing else for the version.

## Phase 2 - release notes

There is no changelog file. The notes for each release live in `release-notes/<version>/`, one file per language, committed with the release:

- `en.md`, the English text. It opens the GitHub release body and is the English `releaseNotes` in Loadstone.
- One `<lang>.md` for every other language of the `description` in `loadstone-packages/brante-access.json`. Today that is `de`, `es`, `fr`, `it`, `ja`, `ko`, `pl`, `pt-BR`, `ru`, `tr`, `zh-Hans`, `zh-Hant`. These are Loadstone's language tags, not the mod's `lang/` folder names (`zh-Hans`, not `zh-CN`; `es`, not `es-ES`). `package-loadstone.sh` reads the list from the manifest and fails on a missing, empty, or extra language file.

Writing the English:

- Read `git log v<previous>..HEAD` and pick the player-facing changes (`fix:` and `checkpoint:` commits that change what players hear or can do). Skip docs, roadmap, CLAUDE.md, and Loadstone package edits.
- Match past releases (`gh release view v1.2.0 -R rashadnaqeeb/brante-access`): plain prose, one short paragraph or a few, no headings. Say what changed for the player, and anything the player must do about it (for example, replay a chapter).
- Show the user the exact English text and get approval before writing the file. This text is published verbatim, on GitHub and in Loadstone, before every install.

Translating:

- After approval, translate the English into each other language. Same meaning, nothing added or dropped. For game and mod terms, reuse the words the mod already speaks in that language (`lang/<folder>/ui.txt`) and the wording style of the manifest's existing translations.
- Tell the user the translations were written by you, in which languages.

## Phase 3 - build the zip (Windows)

- From the Mac: `vmps package.ps1` from the repo root.
- In a Windows Claude session: `dotnet msbuild scripts/package.proj -t:Package` from the repo root, adding `-p:GameDir="<game folder>"` when the game is not at the default Steam path. Do not run `powershell.exe` from the Bash tool there (CLAUDE.md, Gotchas).
- Output: `artifacts/BranteAccess-<version>.zip`, a Release build (dev server compiled out) laid out to extract into the game folder: `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `prism.dll`, `BranteAccess-README.txt`, `BranteAccess-KEYS.txt` at the root, BepInEx under `BepInEx/core/`, and the mod under `BepInEx/plugins/BranteAccess/` (`BranteAccess.dll`, `BranteAccess.Core.dll`, `module/BranteAccess.Module.dll`, `lang/`, `licenses/`). Check it with `unzip -l`.
- A build failure stops the release. Fix nothing silently.

## Phase 4 - Loadstone release manifest (Mac)

Run `./package-loadstone.sh` from the repo root. With no arguments it takes the version from `Plugin.cs`, the zip from `artifacts/`, the notes from `release-notes/<version>/`, and writes `artifacts/loadstone-release.json`. It:

- builds the Loadstone CLI in the checkout (`cargo build --release -p loadstone-cli`);
- refuses a zip that is not named `BranteAccess-<version>.zip`, lacks `BepInEx/plugins/BranteAccess/BranteAccess.dll` (the manifest's post-extract check), or whose plugin reports a different version;
- runs `loadstone package` with the frozen project manifest, the zip's sha256, and the notes in every language (`--notes-file en.md` plus `--notes-file LANG=LANG.md` per translation);
- runs `loadstone validate --scope loadstone-packages artifacts/loadstone-release.json` and fails on any error or warning (a warning here means a missing or stale translation).

If `loadstone-packages/` changed during this release cycle, also run `../loadstone/target/release/loadstone validate loadstone-packages`.

Any rebuild of the zip after this needs the script re-run, or the hash no longer matches and Loadstone refuses the download.

An install smoke test cannot run as is on the Mac: the mod is Windows only and the CLI refuses it there. On Windows it can: `loadstone install brante-access --scope loadstone-packages --game-dir <fake game dir holding an empty "The Life and Suffering of Sir Brante.exe"> --state-dir <scratch dir> --local-release artifacts/loadstone-release.json --yes`, then `loadstone uninstall --game sir-brante brante-access --state-dir <same scratch dir> --yes`. Optional; the validation above is the gate.

## Phase 5 - commit, tag, push

- Build before committing, so a failed build pushes nothing. At this point the tree holds exactly the release edits.
- One commit with `src/BranteAccess/Plugin.cs` (if it changed) and `release-notes/<version>/`, message `release: version <version>` plus the standard co-author line. `artifacts/` is gitignored and is never committed.
- `git tag v<version>`, then `git push origin main v<version>`.

## Phase 6 - publish

Write the GitHub release body to `artifacts/release-body.md`: the contents of `release-notes/<version>/en.md`, then these paragraphs, built from the current README and past releases (re-read `README.md` and adjust if the install story changed):

```
Install: the easiest way is the Loadstone mod manager: download RashadsAccessMods.exe from https://github.com/rashadnaqeeb/loadstone-registry/releases/latest, run it, choose Brante Access in its list of mods and press Install, or Update if you already have it. To install by hand instead, unzip BranteAccess-<version>.zip directly into the game folder (the one containing "The Life and Suffering of Sir Brante.exe"). That is the entire install - the archive bundles BepInEx, the mod, the Prism speech library, and all 14 game languages. Then launch the game normally and listen for the startup announcement. Upgrading by hand from an earlier version: extract over the existing install and overwrite when prompted.

Uninstall: in Loadstone, press Uninstall. By hand, delete winhttp.dll from the game folder (or remove the BepInEx folder entirely).

Key reference: see BranteAccess-KEYS.txt at the archive root, or KEYS.md in this repository.

Requires Windows and a screen reader (NVDA, JAWS, or SAPI fallback).
```

Then, from the repo root on the Mac:

```
gh release create v<version> artifacts/BranteAccess-<version>.zip artifacts/loadstone-release.json --title "Brante Access <version>" --notes-file artifacts/release-body.md
```

## Phase 7 - confirm the release

All of these must hold; report each:

- `gh release view v<version> -R rashadnaqeeb/brante-access --json tagName,name,assets` lists exactly two assets, `BranteAccess-<version>.zip` and `loadstone-release.json`, both with state `uploaded`.
- The zip asset's `digest` equals `sha256:` plus `shasum -a 256 artifacts/BranteAccess-<version>.zip`.
- What Loadstone fetches is this release: `curl -sL https://github.com/rashadnaqeeb/brante-access/releases/latest/download/loadstone-release.json` has `"version": "<version>"` and an artifact `BranteAccess-<version>.zip` whose `sha256` is that same hash. Save it to a scratch file and run `../loadstone/target/release/loadstone validate --scope loadstone-packages <file>`: 0 errors, 0 warnings.

## Phase 8 - clean up

- Delete `artifacts/BranteAccess-<version>.zip`, `artifacts/loadstone-release.json`, and `artifacts/release-body.md`, so a later run cannot publish a stale file.
- If the user plays with a dev build in the VM's game, offer to redeploy (`vmps build.ps1`, game closed) so the local game carries the released version.
- Report: the release URL, the English notes as published, the languages the notes were translated into, and the Phase 7 results.

## Adding loadstone-release.json to an existing release

For a published release that has the zip but no `loadstone-release.json` (v1.2.0 shipped that way). Uploading to a published release is public: do it only when the user asks.

1. Confirm the current `loadstone-packages/brante-access.json` fits that zip: the zip extracts to the game folder root and contains `BepInEx/plugins/BranteAccess/BranteAccess.dll` and `BranteAccess-KEYS.txt` (`unzip -l`). The packaging layout has been unchanged since v1.0.0 (`git log -- scripts/package.proj package.ps1`); if it changed after that release, the manifest from that release's era is the one to freeze.
2. Download the zip into a fresh scratch folder: `gh release download v<version> -R rashadnaqeeb/brante-access -p BranteAccess-<version>.zip -D <scratch>`.
3. Write that release's notes in every manifest language (Phase 2; the English is the changes paragraph of the published body, approved by the user).
4. `./package-loadstone.sh --version <version> --zip <scratch>/BranteAccess-<version>.zip --notes-dir <notes dir> --out <scratch>/loadstone-release.json`.
5. `gh release upload v<version> <scratch>/loadstone-release.json -R rashadnaqeeb/brante-access`, then confirm as in Phase 7 (the `latest/download` URL only applies if it is the latest release; otherwise fetch `releases/download/v<version>/loadstone-release.json`).

## Failure and re-run notes

- Every phase is re-runnable. If publishing fails after the tag was pushed, fix the cause and re-run Phase 6; the tag and artifacts are still valid.
- If the release was created wrong, `gh release delete v<version> -R rashadnaqeeb/brante-access` removes it and its assets but keeps the tag; re-run Phase 6. Delete and re-push the tag only if the tagged commit itself is wrong.
- Never replace a published zip under the same version. Loadstone pins the zip by the hash in `loadstone-release.json`, and players who installed by hand trust the version number; ship a new version instead.
