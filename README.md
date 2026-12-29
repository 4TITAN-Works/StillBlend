# StillBlend

StillBlend is a lightweight Windows photo editor that blends an original photo with a DLSS 5 render. Adjust the mix from 0 to 200% and export the result at the original resolution, without overlays.

## Quick start

1. Extract the Windows ZIP and run **StillBlend.exe**. The interface is in German.
2. Select **Foto öffnen** or drop a still image into the window.
3. Choose **DLSS berechnen** to render locally. Check the detected player path before confirming. Alternatively, select **Vorhandenes DLSS-Bild laden** to import an existing render with the same dimensions.
4. Adjust **Mix**. Press **C** for a draggable comparison or hold **Space** to see the original.
5. Press **Ctrl+S** to export a clean PNG or JPEG. The zoom level and divider stay out of the saved image.

## How it works

At 0% you see the original. At 100% you see the full render. Between those values, the slider blends in linear light. Above 100%, it amplifies the change in luminance while keeping the rendered colors in proportion. Moving the slider never starts another neural render.

## Requirements

- Windows x64 with .NET Framework 4.8.
- To generate a render, use a compatible RTX GPU, driver and the full [DLSS 5 Video Player 0.30.0](https://github.com/2600th/dlss5-video-player/releases) package. The full player package includes an experimental third-party runtime. StillBlend does not bundle the player. Some components are unsigned. Only use software you trust.
- No player or RTX GPU is needed to blend an existing pair of images.

## Files and privacy

StillBlend processes images locally. It passes temporary PNGs to the external renderer and attempts to remove them after processing. The player can create its own logs or cache files. Exports are 8-bit SDR images with no copied camera or GPS metadata. To keep transparency, use PNG.

StillBlend is an independent project with no affiliation to NVIDIA or the player project.

## Build from source

Run `build.cmd` from the source directory on Windows x64 with .NET Framework 4.8. The build produces `StillBlend.exe` and requires no third-party packages.
