# Developing Sled Tuner

## Building

1. Install **MelonLoader** into Sledders (MelonLoader installer → pick `Sledders.exe`). Run the game once, then close it.
2. Install the **.NET SDK 8** (or newer) from https://dotnet.microsoft.com/download.
3. Build (from this folder):

   ```powershell
   dotnet build -c Release
   ```

   If the game isn't in the default Steam folder, add `-p:GamePath="D:\path\to\Sledders"`.
   The build copies `SledTuner.dll` into `Sledders\Mods` automatically.
4. Start the game, get on a sled, and press **F8**.

## Working from two PCs

On a new PC:

1. Install Git, the .NET 8 SDK, Sledders, and MelonLoader (run the game once afterwards).
2. Clone the repo: `git clone https://github.com/Sutekh285/SledTuner.git`
3. Build as above (add `-p:GamePath=...` if Sledders is on another drive).

Before starting work on either PC, run `git pull` to get the latest changes. When you're done, commit and `git push`.
Your per-sled saves and `parts.cfg` live in each PC's `Sledders\UserData\SledTuner` folder and are **not** synced.

**Claude conversation history** is kept in `claude-history` so nothing is lost between PCs:

- Before you commit and push, save the latest conversation into the repo:
  `powershell -ExecutionPolicy Bypass -File claude-history\save.ps1`
- After `git pull` on the other PC, put it where Claude finds it, then pick it up with `claude --resume` in the
  project folder: `powershell -ExecutionPolicy Bypass -File claude-history\restore.ps1`

Both scripts assume Claude is opened in the folder that holds this repo (e.g. `C:\Sledders Tuner Mod`). If it's somewhere
else, add `-ProjectPath "D:\path\to\that folder"`. `restore.ps1` never overwrites a newer conversation on that PC.
`CLAUDE.md` has the detailed notes on how the mod works and what we learned about Sledders.

## Release

`powershell -ExecutionPolicy Bypass -File release.ps1` builds Release and makes
`..\Builds\SledTuner-<version>.zip` (`SledTuner.dll`, `README.md`, `LICENSE`). Upload that zip to a GitHub release
tagged `v<version>`.

## Limits of the scanner

- Written for **Mono** Unity games. If Sledders' folder has `GameAssembly.dll` and no `Sledders_Data\Managed\Assembly-CSharp.dll`, it's an IL2CPP build and the scanner needs changing.
- If the game's data folder isn't called `Sledders_Data`, build with `-p:DataFolder="Whatever_Data"`.
