# Third-Party Licenses

PlatypusTools uses the following open-source projects. We are grateful to their authors and contributors.

---

## whisper.cpp

**Repository:** https://github.com/ggml-org/whisper.cpp

**License:** MIT License

```
MIT License

Copyright (c) 2022-2024 Georgi Gerganov

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

**Usage in PlatypusTools:**
- Speech-to-text transcription for auto-captioning
- Audio transcription in Video Editor
- Voice command recognition

---

## FFmpeg

**Website:** https://ffmpeg.org

**License:** GPLv3 for the bundled build

The bundled FFmpeg, ffprobe, and ffplay are built from source with GPLv3
configuration. Their license text, corresponding-source location, and
third-party notices accompany the executables in `Tools\ffmpeg`. The exact
source, linked-library sources, and build materials are distributed with the
release. See the [FFmpeg build and source guide](scripts/ffmpeg/README.md).

**FFmpeg notice for LGPL builds:**

```
FFmpeg is free software; you can redistribute it and/or
modify it under the terms of the GNU Lesser General Public
License as published by the Free Software Foundation; either
version 2.1 of the License, or (at your option) any later version.

FFmpeg is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
Lesser General Public License for more details.

You should have received a copy of the GNU Lesser General Public
License along with FFmpeg; if not, write to the Free Software
Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA 02110-1301 USA
```

**Usage in PlatypusTools:**
- Video encoding and decoding
- Audio processing
- Media file analysis and metadata extraction
- Video editing and export
- Frame extraction for preview

---

## ExifTool

**Website:** https://exiftool.org

**Author:** Phil Harvey

**License:** Perl Artistic License / GPL

**Usage in PlatypusTools:**
- Metadata extraction from images and videos
- EXIF data reading and writing

---

## TagLib#

**Repository:** https://github.com/mono/taglib-sharp

**License:** LGPL 2.1

**Usage in PlatypusTools:**
- Audio file metadata reading
- ID3 tag extraction

---

## Microsoft Authentication Library for JavaScript

**Repository:** https://github.com/AzureAD/microsoft-authentication-library-for-js

**License:** MIT. The copyright and license notice is distributed in
`Licenses/msal-browser.LICENSE`. The locally embedded browser and redirect
bridge bundles are from `@azure/msal-browser` 5.30.0.

**Usage in PlatypusTools:**
- Entra ID sign-in for Platypus Remote

---

## SixLabors.ImageSharp

**Repository:** https://github.com/SixLabors/ImageSharp

**License:** [Six Labors Split License](https://github.com/SixLabors/ImageSharp/blob/v3.2.0/LICENSE).
The applicable license depends on the usage and eligibility described in its
terms. ImageSharp 3.2.0 also requires an appropriate Six Labors license key at
build time for direct dependencies; see [Six Labors licensing](https://sixlabors.com/pricing/).

**Usage in PlatypusTools:**
- Image processing and resizing
- Format conversion

---

## Acknowledgments

This project also benefits from the following resources:
- OpenAI Whisper models (Apache 2.0 License) - Base speech recognition models
- Hugging Face model hosting for Whisper models

---

## Contributing Attribution

When contributing to PlatypusTools, please ensure any third-party code or libraries are properly licensed and attributed in this file.

Last updated: January 2026
