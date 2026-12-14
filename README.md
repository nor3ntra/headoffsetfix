# HeadOffsetFixer

A BONELAB MelonLoader mod that fixes the local player's avatar clone for external camera views.

This repository contains a compatibility repair based on the supplied HeadOffsetFixer 1.3.0 binary. The repair changes how the source avatar is paired with its display clone:

- Bones are matched by a full transform hierarchy path (sibling index + object name), not by the enumeration order of `SkinnedMeshRenderer.bones`.
- Renderer components are matched by hierarchy path and concrete renderer type, and missing matches are skipped instead of indexing into a second array blindly.
- Null and out-of-hierarchy bone references are ignored safely.
- Renderer materials are mirrored through `sharedMaterials`; mesh swaps and renderer enabled state are also synchronised.
- The original avatar remains visible as a fallback unless every source renderer has a matching clone renderer.

These changes address the fragile index-based pairing in the 1.3.0 implementation, which could associate the wrong source/destination transforms or renderers on avatars with unusual or differing rig layouts.

## Build requirements

- Windows with the .NET 6 SDK installed.
- BONELAB for PC with MelonLoader installed and launched at least once so its IL2CPP assemblies exist.
- BoneLib installed in the game's `Mods` folder.

The game and MelonLoader assemblies are deliberately not included in this repository. They are referenced from your local BONELAB installation.

## Build

Open PowerShell in this repository and run:

```powershell
.\build.ps1 "C:\Path\To\BONELAB"
```

Or set the environment variable and run `dotnet build`:

```powershell
$env:BONELAB_DIR = "C:\Path\To\BONELAB"
dotnet build .\HeadOffsetFixer.csproj -c Release
```

The post-build target copies `HeadOffsetFixer.dll` into `BONELAB\Mods` automatically.

## In-game behaviour

The BoneMenu page remains named **HeadOffsetFixer** and retains the **Ignore Spectator Camera** toggle. The headset camera continues to use the original avatar renderers; other external cameras use the synchronised clone when available.

## Attribution

The original HeadOffsetFixer mod is by **notnotnotswipez**. This repository is a community repair based on the behaviour of the supplied 1.3.0 binary; it is not an official release from the original author. Please retain appropriate attribution when redistributing.
