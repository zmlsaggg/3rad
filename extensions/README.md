# Browser extensions

Extension packages are intentionally not committed to this repository. The build script downloads the official Chrome Web Store CRX packages and unpacks them locally:

- SponsorBlock: `mnjggcdmjocbbbhaepdhchncahnbgone`
- uBlock Origin Lite: `ddkjiahejlhfcafbddmgiahcphecmpfh`

Run `pwsh ./scripts/Download-Extensions.ps1` before publishing. The browser only loads unpacked extensions from this directory. The downloaded extension code and licenses remain those of their publishers.
