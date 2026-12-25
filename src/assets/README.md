# Icon files

`HdlcGatewayTest.svg` is the drawing. Everything else here is made from it and committed, so
the GitHub build only copies files and never draws or installs a drawing tool.

| File | Used by |
|---|---|
| `icons/HdlcGatewayTest-<size>.png` (16, 24, 32, 48, 64, 128, 256, 512, 1024) | the Linux package (16 to 512) and the Mac icon file |
| `HdlcGatewayTest.icns` | the macOS application bundle |

## After changing the drawing

Make the files again and commit them with the drawing. With Inkscape and `png2icns`
(package `icnsutils`) on Linux or WSL, from this folder:

```sh
for s in 16 24 32 48 64 128 256 512 1024; do
  inkscape HdlcGatewayTest.svg --export-type=png --export-width=$s --export-height=$s \
           --export-filename=icons/HdlcGatewayTest-$s.png
done
png2icns HdlcGatewayTest.icns icons/HdlcGatewayTest-16.png icons/HdlcGatewayTest-32.png \
         icons/HdlcGatewayTest-128.png icons/HdlcGatewayTest-256.png \
         icons/HdlcGatewayTest-512.png icons/HdlcGatewayTest-1024.png
```
