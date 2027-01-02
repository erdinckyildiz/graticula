# The serving image (ADR-016 §2).
#
# No GDAL and no Python, which is A-016's rule and ADR-015 §7's, and is trivially
# true for v1 because Q-88 cut both. When the job worker arrives it gets its own
# image and this one stays as it is — that separation is the whole reason there
# is more than one image.

# <b>Whether the image carries Chinese, Japanese and Korean labels — ADR-100 §4.</b> `0` by
# default, because Noto Sans CJK adds 36 MB of glyph ranges and a 16 MB font to an image most
# deployments of this product never label in those scripts with; `1` builds them in:
#
#   docker build -f deploy/server.Dockerfile --build-arg GLYPHS_CJK=1 -t graticula:cjk .
#
# Declared before the first `FROM` because a `FROM` below names a stage by it.
ARG GLYPHS_CJK=0

# ---------------------------------------------------------------------------
# <b>GDAL for the import reader, without Poppler — ADR-254.</b> Owner decision 2026-11-01 on D-380,
# *"PDF'siz GDAL'a geç"*: the MaxRev.Gdal payload this image carried until then linked Poppler
# (GPL-2.0-or-later) into libgdal and into every SWIG wrapper. GDAL now comes from the conda-forge
# packages `deploy/gdal/gdal-natives.lock.json` pins by SHA-256 — libgdal-core, the JPEG 2000, NetCDF
# and HDF plugins, gdal-csharp's wrappers — and `tools/gdal-natives.py` lays out exactly the libraries
# the wrappers need, for both architectures, from the build machine. Nothing runs under emulation: the
# script only downloads, checks and copies. It fails the build on a GPL library, on a file named
# Poppler, PDFium, PoDoFo or librttopo, on a wrapper missing an entry point the C# calls, and on a
# library needing a newer libstdc++ than noble's. Python is here and not in the SDK stage, which has
# none; `zstd` because this Python predates `compression.zstd` and a .conda file is zstd inside a zip.
FROM --platform=$BUILDPLATFORM python@sha256:7a8b475003c4fe15a2cd4e55e5cfc2f3560bdc9333d624f24cdd6d4340fd7a17 AS gdal
RUN apt-get update && apt-get install --yes --no-install-recommends zstd && rm -rf /var/lib/apt/lists/*
WORKDIR /repo
COPY tools/gdal-natives.py tools/gdal-natives.py
COPY deploy/gdal/gdal-natives.lock.json deploy/gdal/gdal-natives.lock.json
RUN python -I tools/gdal-natives.py fetch linux-x64 /gdal/linux-x64 \
 && python -I tools/gdal-natives.py fetch linux-arm64 /gdal/linux-arm64
# <b>PDFium, for a PDF's first page as its picture — ADR-268.</b> Its own lock and its own folder: it is
# not GDAL's PDF driver, which stays out, and gdal-natives.py still refuses it inside GDAL's closure.
COPY tools/pdfium-natives.py tools/pdfium-natives.py
COPY deploy/pdfium/pdfium-natives.lock.json deploy/pdfium/pdfium-natives.lock.json
RUN python -I tools/pdfium-natives.py fetch linux-x64 /pdfium/linux-x64 \
 && python -I tools/pdfium-natives.py fetch linux-arm64 /pdfium/linux-arm64

# ---------------------------------------------------------------------------
# <b>IfcOpenShell's IfcConvert for a 3D object layer's IFC models — ADR-283 §5.2.</b> The release pinned by
# SHA-256 in tools/ifcconvert-fetch.sh, both architectures, laid out with only what converting to glb loads: none of
# its CGAL kernels (GPL-3.0-or-later), none of its OpenGL libraries. Nothing runs here; the script downloads, checks
# and copies.
FROM --platform=$BUILDPLATFORM python@sha256:7a8b475003c4fe15a2cd4e55e5cfc2f3560bdc9333d624f24cdd6d4340fd7a17 AS ifcconvert
RUN apt-get update && apt-get install --yes --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
COPY tools/ifcconvert-fetch.sh tools/ifcconvert-fetch.sh
RUN sh tools/ifcconvert-fetch.sh amd64 /ifc/amd64 && sh tools/ifcconvert-fetch.sh arm64 /ifc/arm64

# ---------------------------------------------------------------------------
# <b>usd2glb, our own USD to glb converter, against tinyusdz (Apache-2.0) — ADR-283 §5.2.</b> tinyusdz at the
# commit tools/usd2glb/TINYUSDZ names, checked after the clone. Cross-compiled on the build machine for the target's
# architecture rather than compiled under emulation, which would take most of an hour.
FROM --platform=$BUILDPLATFORM ubuntu:noble AS usd2glb
ARG TARGETARCH
RUN apt-get update && apt-get install --yes --no-install-recommends cmake make git ca-certificates binutils \
      g++-x86-64-linux-gnu g++-aarch64-linux-gnu binutils-x86-64-linux-gnu binutils-aarch64-linux-gnu \
 && rm -rf /var/lib/apt/lists/*
COPY tools/usd2glb/ /usd2glb-src/
RUN set -eu; read -r tag commit < /usd2glb-src/TINYUSDZ; \
    git clone --quiet --branch "$tag" https://github.com/lighttransport/tinyusdz /tinyusdz; \
    test "$(git -C /tinyusdz rev-parse HEAD)" = "$commit"; \
    case "$TARGETARCH" in amd64) triple=x86_64-linux-gnu ;; arm64) triple=aarch64-linux-gnu ;; *) exit 1 ;; esac; \
    cmake -S /usd2glb-src -B /b -DCMAKE_BUILD_TYPE=Release -DTINYUSDZ_DIR=/tinyusdz \
      -DCMAKE_CXX_COMPILER="$triple-g++" -DCMAKE_C_COMPILER="$triple-gcc" -DCMAKE_SYSTEM_NAME=Linux > /dev/null; \
    cmake --build /b --target usd2glb -j"$(nproc)" > /dev/null; \
    "$triple-strip" /b/usd2glb; \
    mkdir -p /out && cp /b/usd2glb /out/ && cp /tinyusdz/LICENSE /out/LICENSE-tinyusdz.txt

# ---------------------------------------------------------------------------
# <b>`$BUILDPLATFORM`, so a two-architecture build compiles once — D-262.</b> The publish
# below is portable (`UseAppHost=false`, no runtime identifier), so its output runs on amd64
# and arm64 alike and there is nothing to gain from running the SDK under emulation. Only the
# runtime stage is architecture-specific, and all it does there is install curl and add a user.
#
# <b>The SDK is 10 and the target is still net9.0 — owner, 2026-11-15.</b> v1.0.516's image did
# not build: this stage compiled with SDK 9 while every other build (the developer machines,
# and CI, which takes the runner's newest SDK) compiled with 10, and SDK 9 reports CS1998 where
# 10 does not, so an error no other build could see stopped only this one. global.json now pins
# SDK 10 everywhere. Only the compiler moved: the runtime stage below is still aspnet:9.0.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /src

# <b>The release's number, into the binary and not only onto the image.</b> It reached
# `org.opencontainers.image.version` on the runtime stage and stopped there, so
# `/admin/health` answered `1.0.0.0` — .NET's default — for every build this project has ever
# made. `AdminEndpoints` says so in its own remark: *the assembly version is 1.0.0.0 and has
# been all year; it answers which product, never which build.*
#
# <b>It became worth wiring on 2026-09-10</b>, when the owner decided that every commit is a
# release: with forty versions a month, *which one is this* is a question an operator asks of
# the server rather than of `docker inspect`, and the answer has to be in the process.
#
# `dev` when nobody says, which is what a local `docker compose build` is.
ARG VERSION=dev

# Manifests first, so a source change does not re-download the world. There is
# no lock file to copy: central package management lives in Directory.Packages.
#
# <b>`Directory.Build.targets` was not in this list until 2026-09-10, and its absence
# is the second independent reason no shipped image could do overlay or import —
# [D-235](../docs/architecture-debt.md).</b> That file is where the sibling
# executables are copied beside the host, so a build context without it produces a
# host with no `overlay/` and no `importer/` and no error of any kind: MSBuild does
# not miss a targets file it was never told about. The first reason is that the
# targets ran `AfterTargets="Build"` into `$(OutDir)` and a publish assembles
# `$(PublishDir)`; both had to be repaired, and repairing either alone would have
# left the image exactly as broken with one fewer thing to look at.
COPY Directory.Build.props Directory.Build.targets Directory.Packages.props graticula.sln ./
COPY src/ src/
COPY tests/ tests/

# <b>One file from outside `src/`, and leaving it out broke the build entirely —
# [D-169](../docs/architecture-debt.md).</b> `Graticula.Render.Skia` embeds
# `tools/fonts/DejaVuSans.ttf` as the face it draws labels with (ADR-027, D-161), so a
# context without it fails at compile with `CS1566: Error reading resource`. Measured
# 2026-08-26: no image had ever been built from this file, and it did not build.
# Copied narrowly rather than as `tools/`, which otherwise holds the register scripts
# and belongs in no serving image.
COPY tools/fonts/ tools/fonts/

# The import reader's GDAL, laid out above; the reader's build copies it beside itself rather than
# fetching it (`GdalFetch=false`), for both architectures (`GdalRuntimes`, from the environment because
# MSBuild's `/p:` splits a value at a comma as well as at a semicolon) — ADR-254.
COPY --from=gdal /gdal/ .gdal/
COPY --from=gdal /pdfium/ .pdfium/

# Only the host, and only what it references. Building the solution here would
# pull the test projects and their packages into the image layer cache for no
# benefit.
# <b>Both version properties, or neither.</b> A release passes a number and the assembly
# carries it; anything else — a local `docker compose build`, where `VERSION` is `dev` — passes
# nothing and the assembly keeps .NET's default, which is what a build nobody released should
# say.
#
# <b>The first version of this said `InformationalVersion` is a free string that survives
# `dev`, and that was asserted rather than measured.</b> It is not free: NuGet validates it
# too, and the release failed with *'dev' is not a valid version string* from
# `NuGet.targets(178,5)`. **The gate caught it before anything was published** — `release.yml`
# runs the quickstart rehearsal against a built-from-source stack first, and the rehearsal
# builds with no build-arg, which is exactly the `dev` path the claim was wrong about.
# <b>And `VERSION` is unset before `dotnet` runs, which is the whole of the second failure.</b>
# A Docker `ARG` becomes an environment variable inside `RUN`; MSBuild reads environment
# variables as properties; and MSBuild property names are **case-insensitive**. So `VERSION=dev`
# arrived as the property `Version=dev` with nobody passing it, NuGet refused it, and passing
# no properties at all did not help — the second attempt failed exactly like the first, for a
# reason the first attempt had hidden.
RUN set -eu; \
    v="$VERSION"; unset VERSION; \
    if printf '%s' "$v" | grep -Eq '^[0-9]+(\.[0-9]+){1,3}$'; then \
      set -- /p:Version="$v" /p:InformationalVersion="$v"; \
    else \
      set --; \
    fi; \
    GdalRuntimes=linux-x64,linux-arm64 dotnet publish src/Graticula.Host/Graticula.Host.csproj \
      --configuration Release \
      --output /app \
      /p:UseAppHost=false \
      /p:GdalFetch=false \
      /p:PdfiumFetch=false \
      "$@"

# <b>Both siblings have to be startable from this image, and for every release so far neither
# was — [D-235](../docs/architecture-debt.md).</b> The publish above is deliberately portable
# (`UseAppHost=false`, [D-262](../docs/architecture-debt.md)) so one compile serves amd64 and
# arm64, and an apphost is native code for exactly one of them. `Directory.Build.targets` copies
# each sibling's build output here and its own `Error` checks that the copy was not empty — which
# it never was. What was missing is the one file the server launches, so every published image
# logged *the geometry overlay worker is not installed* and refused every overlay operation,
# every File Geodatabase and every shapefile, with the whole dependency closure sitting in the
# directory beside it. The host now starts the portable assembly with its own .NET
# (`SiblingProcess`), and this asserts that the assembly is there to start — the exact two paths
# that code looks at.
#
# <b>And the third, the offline reader — ADR-288 condition 7.</b> What Field Maps or Pro uploads to synchronizeReplica is
# read there, never in the server, so an image without it refuses every offline sync that carries edits.
RUN test -f /app/overlay/Graticula.Overlay.Worker.dll \
 && test -f /app/importer/Graticula.Import.Reader.dll \
 && test -f /app/offline/Graticula.Offline.Reader.dll \
 && test -f /app/reportpdf/Graticula.Report.Pdf.dll

# <b>The reader's GDAL, one architecture per image — ADR-254.</b> Moved out of /app so the runtime stage
# copies only its own architecture's, as it does DuckDB's extensions; the directories are named the way
# Docker names architectures so one `TARGETARCH` selects them. And no Poppler anywhere in what ships: the
# script refused it already, and this is the check on the artefact rather than on the script.
RUN test -f /app/importer/gdal/linux-x64/lib/libgdal.so.39 \
 && test -f /app/importer/gdal/linux-arm64/lib/libgdal.so.39 \
 && test -f /app/importer/gdal/linux-x64/lib/libgdal_wrap.so \
 && test -s /app/importer/gdal/linux-x64/licenses/PACKAGES.txt \
 && test -z "$(find /app -iname '*poppler*' -o -iname '*rttopo*')" \
 && test -z "$(find /app -iname '*pdfium*' -not -path '/app/importer/pdfium/*' -not -path '/app/importer/pdfium')" \
 && test ! -e /app/importer/runtimes \
 && mkdir -p /gdal-out/amd64 /gdal-out/arm64 \
 && mv /app/importer/gdal/linux-x64 /gdal-out/amd64/ \
 && mv /app/importer/gdal/linux-arm64 /gdal-out/arm64/ \
 && rmdir /app/importer/gdal \
 && test -f /app/importer/pdfium/linux-x64/libpdfium.so \
 && test -f /app/importer/pdfium/linux-arm64/libpdfium.so \
 && test -s /app/importer/pdfium/linux-x64/licenses/PDFIUM-LICENSE \
 && mkdir -p /pdfium-out/amd64 /pdfium-out/arm64 \
 && mv /app/importer/pdfium/linux-x64 /pdfium-out/amd64/ \
 && mv /app/importer/pdfium/linux-arm64 /pdfium-out/arm64/ \
 && rmdir /app/importer/pdfium

# <b>DuckDB's native library for the two architectures this image is built for, and not the
# other three — ADR-066.</b> The package carries it for linux-x64, linux-arm64, win-x64,
# win-arm64 and osx, and a portable publish copies all five: 111 MB of macOS and Windows library
# into an image that runs on neither. The .NET host picks `runtimes/<rid>/native` by the
# architecture it starts on, so the two Linux directories are the whole of what is read here.
#
# <b>And the two notices travel with the library</b>, for the reason the DejaVu notice does below:
# both are MIT, whose one obligation is that the copyright notice accompanies every copy, and an
# image is a copy. They are read out of the package that was restored rather than typed here.
RUN rm -f /app/runtimes/osx/native/libduckdb.dylib \
          /app/runtimes/win-x64/native/duckdb.dll \
          /app/runtimes/win-arm64/native/duckdb.dll \
 && test -f /app/runtimes/linux-x64/native/libduckdb.so \
 && test -f /app/runtimes/linux-arm64/native/libduckdb.so \
 && bindings="$(ls -d /root/.nuget/packages/duckdb.net.bindings.full/*/ | head -n 1)" \
 && cp "${bindings}LICENSE-DuckDB.txt" /app/LICENSE-DuckDB.txt \
 && cp "${bindings}LICENSE.md" /app/LICENSE-DuckDB.NET.txt

# <b>Oracle's managed driver, with the two files its terms ask to travel with it — ADR-205 condition 1.</b>
# The Oracle Free Distribution, Hosting, and Use Terms permit redistributing the unmodified driver with
# its licence; `info.txt` carries the third-party notices. Read out of the restored package, as DuckDB's
# are, and the build fails if the driver or either file is missing.
RUN test -f /app/Oracle.ManagedDataAccess.dll \
 && oracle="$(ls -d /root/.nuget/packages/oracle.manageddataaccess.core/*/ | head -n 1)" \
 && cp "${oracle}LICENSE.txt" /app/LICENSE-Oracle.ManagedDataAccess.txt \
 && cp "${oracle}info.txt" /app/NOTICE-Oracle.ManagedDataAccess.txt \
 && test -s /app/LICENSE-Oracle.ManagedDataAccess.txt \
 && test -s /app/NOTICE-Oracle.ManagedDataAccess.txt

# <b>OfficeIMO's third-party notices travel with the report PDF engine — ADR-302.</b> OfficeIMO.Core incorporates a VP8
# encoder under Apache-2.0 and a transform under WebM's BSD-3-Clause, and hyphenation patterns under their own terms; the
# package carries their notices and licence files, read here out of the restored package as Oracle's are. Its MIT text,
# which the packages state only as an expression, is in `deploy/` and copied in the runtime stage.
RUN test -f /app/reportpdf/Graticula.Report.Pdf.dll \
 && officeimo="$(ls -d /root/.nuget/packages/officeimo.core/*/ | head -n 1)" \
 && cp "${officeimo}THIRD-PARTY-NOTICES.md" /app/reportpdf/THIRD-PARTY-NOTICES-OfficeIMO.md \
 && cp -r "${officeimo}Licenses" /app/reportpdf/Licenses-OfficeIMO \
 && test -s /app/reportpdf/THIRD-PARTY-NOTICES-OfficeIMO.md \
 && test -s /app/reportpdf/Licenses-OfficeIMO/CodeGlyphX-LICENSE.txt

# <b>Skia's and HarfBuzz's native libraries for the two architectures too, and for the same
# reason — ADR-100.</b> Adding the shaper is what made this visible: a portable publish copies
# HarfBuzz for sixteen runtime identifiers, **103 MB**, and measuring that showed Skia had been
# doing the same since ADR-041 — **513 MB between them** of Windows, macOS, musl, 32-bit ARM,
# LoongArch and RISC-V builds in an image that runs on glibc amd64 and arm64 and nothing else.
# Only `native` directories are touched: `runtimes/unix` and `runtimes/linux` hold managed
# assemblies other packages need, and this does not go near them.
RUN find /app/runtimes -path '*/native/*' \( -iname '*SkiaSharp*' -o -iname '*HarfBuzzSharp*' \) \
      ! -path '/app/runtimes/linux-x64/*' ! -path '/app/runtimes/linux-arm64/*' -delete \
 && test -f /app/runtimes/linux-x64/native/libSkiaSharp.so \
 && test -f /app/runtimes/linux-arm64/native/libSkiaSharp.so \
 && test -f /app/runtimes/linux-x64/native/libHarfBuzzSharp.so \
 && test -f /app/runtimes/linux-arm64/native/libHarfBuzzSharp.so

# <b>SQLite's native library for the two architectures too, in the host's directory and in `offline/` — ADR-288, D-402.</b>
# `SQLitePCLRaw.lib.e_sqlite3` carries `libe_sqlite3` for twenty-two runtime identifiers (Windows, macOS, Mac Catalyst, musl, 32-bit
# ARM, MIPS, PowerPC, s390x, RISC-V, WebAssembly), and a portable publish copies them all twice, once for the host (which still
# references the adapter) and once for the offline reader beside it: **65 MB** of libraries an image that runs on glibc amd64
# and arm64 never loads, measured on a publish on 2026-11-15 (the directory was 1,115 MB and 1,056 MB after this). Only the two
# Linux directories are kept, the same rule as Skia's above. The reader that parses an uploaded file loads the one in
# `offline/runtimes`; the host loads the one in `runtimes`. And the two notices travel with the library, as DuckDB's do: both
# packages declare their licence only as an SPDX expression, so the text and the copyright their nuspecs state are in `deploy/`
# and are copied in the runtime stage, beside MySqlConnector's.
RUN find /app/runtimes /app/offline/runtimes \( -iname 'libe_sqlite3*' -o -iname 'e_sqlite3*' \) \
      ! -path '*/linux-x64/*' ! -path '*/linux-arm64/*' -delete \
 && test -f /app/runtimes/linux-x64/native/libe_sqlite3.so \
 && test -f /app/runtimes/linux-arm64/native/libe_sqlite3.so \
 && test -f /app/offline/runtimes/linux-x64/native/libe_sqlite3.so \
 && test -f /app/offline/runtimes/linux-arm64/native/libe_sqlite3.so \
 && test -z "$(find /app -iname '*e_sqlite3*' \( -name '*.dll' -o -name '*.dylib' -o -name '*.a' \) -not -name 'SQLitePCLRaw*')"

# <b>DuckDB's httpfs extension, for remote GeoParquet — ADR-067 §5.2.</b> Fetched here, at build,
# for the version of DuckDB the package restored, and never at run time: the server loads it by
# path with autoinstall and autoload off. DuckDB checks the extension's signature when it loads,
# so a file altered on the way is refused rather than run. MIT, part of DuckDB itself, under the
# notice copied just above. Both architectures are fetched here and the runtime stage keeps its own.
# The version is the one Directory.Packages.props pins, not whichever the package cache lists first.
RUN version="v$(sed -n 's/.*Include="DuckDB.NET.Data.Full" Version="\([^"]*\)".*/\1/p' Directory.Packages.props)" \
 && test "$version" != "v" \
 && for platform in linux_amd64 linux_arm64; do \
      mkdir -p "/duckdb-extensions/${platform}" \
      && curl --fail --silent --show-error --location --retry 3 \
           "https://extensions.duckdb.org/${version}/${platform}/httpfs.duckdb_extension.gz" \
         | gunzip > "/duckdb-extensions/${platform}/httpfs.duckdb_extension" \
      && test -s "/duckdb-extensions/${platform}/httpfs.duckdb_extension" || exit 1; \
    done

# <b>The glyph ranges come from their own stage, not from the publish above — ADR-100.</b> The
# publish carries the checked-in ranges and they are removed there, so the one place an image's
# glyphs come from is the stage chosen here, and a default image does not carry them twice.
RUN rm -rf /app/glyphs

# ---------------------------------------------------------------------------
# <b>Without CJK: the checked-in ranges, as they are.</b> They are the generator's output, and
# CI regenerates them in the pinned container and fails on a byte of difference (ADR-027
# condition 3), so there is nothing to build. `/out/fonts` carries the Noto licence, since the
# Noto faces are compiled into `Graticula.Render.Skia.dll` and the OFL's one requirement is that
# its text travels with them.
FROM scratch AS glyphs-0
COPY src/Graticula.Host/glyphs/ /out/glyphs/
COPY tools/fonts/OFL.txt /out/fonts/OFL.txt

# <b>With CJK: the whole composite regenerated, with Noto Sans CJK appended — ADR-100 §4.</b>
# Regenerated rather than added to, because a CJK font also fills codepoints in ranges the
# default build already writes, and a range is one file. The base and the four versions that
# decide the bytes are `tools/glyphs.Dockerfile`'s, so every range the default build has comes
# out byte-identical to the checked-in one and only the CJK font's contributions are new. The
# font is fetched here, at build, from its pinned tag and refused unless its SHA-256 is the one
# `tools/fonts/stack.json` records; nothing is fetched at run time (Q-15). Python is in this
# stage and not in the image, which is A-016's rule. And the font itself is kept, in
# `/app/fonts`, because the raster face draws its labels from outlines, not from ranges.
FROM --platform=$BUILDPLATFORM python@sha256:7a8b475003c4fe15a2cd4e55e5cfc2f3560bdc9333d624f24cdd6d4340fd7a17 AS glyphs-1
RUN pip install --no-cache-dir \
        numpy==1.26.4 \
        pillow==12.2.0 \
        scipy==1.15.3 \
        fonttools==4.62.1
WORKDIR /repo
COPY tools/make-glyphs.py tools/make-glyphs.py
COPY tools/fonts/ tools/fonts/
RUN python tools/make-glyphs.py /out/glyphs --cjk \
 && mkdir -p /out/fonts \
 && cp tools/fonts/NotoSansCJKsc-Regular.otf tools/fonts/OFL.txt /out/fonts/

FROM glyphs-${GLYPHS_CJK} AS glyphs

# <b>The report PDF engine's fonts, installed here and only their files copied — ADR-302 §5.3, D-428.</b> 1.0.524 installed the
# four packages in the runtime stage, into /usr/share/fonts, and the server died at its first map drawing on arm64: SkiaSharp's
# NoDependencies native carries its own fontconfig, which scanned the new fonts and called FT_Get_BDF_Property, absent from the
# FreeType bundled beside it ("symbol lookup error", the process gone). Until then /usr/share/fonts was empty and that fontconfig
# had nothing to read. So the files go to a folder no fontconfig looks in, and the engine's child process alone is pointed at it
# (ReportPdfConverter sets its HOME; OfficeIMO reads ~/.fonts). Measured 2026-11-18: the thirteen public templates lay out
# identically from there as from /usr/share/fonts.
FROM mcr.microsoft.com/dotnet/aspnet:9.0-noble AS reportfonts
RUN apt-get update && apt-get install --yes --no-install-recommends \
        fonts-liberation2 fonts-crosextra-carlito fonts-crosextra-caladea fonts-dejavu-core \
 && rm -rf /var/lib/apt/lists/* \
 && mkdir -p /out/.fonts /out/licences \
 && cp -r /usr/share/fonts/truetype/. /out/.fonts/ \
 && for d in /usr/share/doc/fonts-*; do cp "$d/copyright" "/out/licences/$(basename "$d").copyright"; done \
 && test -n "$(find /out/.fonts -name 'Carlito-Regular.ttf')" \
 && test -n "$(find /out/.fonts -name 'LiberationSans-Regular.ttf')"

# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:9.0-noble AS runtime

# curl, for the container healthcheck and for looking around inside a running
# container when something is wrong. The aspnet image ships neither curl nor
# wget, so a healthcheck written against either fails permanently and the
# container is reported unhealthy while serving perfectly.
#
# libldap2, for ADR-089: System.DirectoryServices.Protocols is OpenLDAP's client on Linux. It looks for 2.6 by a name
# noble does not give it, so LdapDirectory loads libldap.so.2 itself. Without the package the image starts, and
# every directory sign-in fails.
#
# postgresql-client-16, for ADR-193: `graticula backup` and `restore` run pg_dump, pg_dumpall and pg_restore against
# the platform store. Its major version has to be at least the server's; the datastore is PostgreSQL 16, and noble's
# own package is 16. A deployment on a newer PostgreSQL points Graticula__PostgresTools at matching tools.
#
# assimp-utils, for ADR-282: a 3D object layer's models in OBJ, COLLADA or FBX are converted to glb by Assimp's
# command-line tool (BSD-3), run as a process of its own per file — nothing of it is linked into the server.
#
# libsqlite3-0, for ADR-283: IfcConvert's glb writer links it.
#
# libgssapi-krb5-2, for ADR-316: .NET's Negotiate handler loads libgssapi_krb5.so.2 for Windows sign-in on Linux. The
# 1.0.529 image already had it (1.20.1, measured 2026-11-23), but only because libcurl4t64 and libpq5 depend on it;
# named here so a change to either does not take Windows sign-in away silently. No gss-ntlmssp: Kerberos only.
RUN apt-get update  && apt-get install --yes --no-install-recommends curl libldap2 postgresql-client-16 assimp-utils libsqlite3-0 libgssapi-krb5-2  && rm -rf /var/lib/apt/lists/*

# ADR-223 §5.6: users' Python toolboxes run on this interpreter and this wheel set, fixed when the image is built —
# nothing is installed at runtime. grapy itself is copied beside the server by the build (src/grapy/grapy).
# ADR-248: PyTorch and torchvision for grapy's deep learning tools, the CPU builds from PyTorch's own index, which holds
# both x86-64 and aarch64 wheels (PyPI's x86-64 wheel brings CUDA's libraries). No pretrained weights are baked in.
# ADR-385: matplotlib draws a notebook's charts.
# ADR-229 condition 5: lazrs is laspy's LAZ backend (MIT); the build fails if laspy cannot find it.
# D-383, owner decision 2026-11-01 ("readline'ı sil, PostGIS'i kabul et"): Ubuntu Python's readline module links GNU
# readline (GPL-3.0) and nothing of ours imports it, so it is removed, and the build fails if it comes back.
RUN apt-get update && apt-get install --yes --no-install-recommends python3 python3-venv && rm -rf /var/lib/apt/lists/* \
 && rm -f /usr/lib/python3*/lib-dynload/readline.cpython-*.so \
 && ! python3 -c "import readline" 2>/dev/null \
 && python3 -m venv /opt/grapy \
 && /opt/grapy/bin/pip install --no-cache-dir numpy pandas shapely pyproj pyarrow pyogrio geopandas rasterio scipy laspy lazrs xarray manifold3d h3 matplotlib \
 && /opt/grapy/bin/pip install --no-cache-dir --index-url https://download.pytorch.org/whl/cpu torch torchvision \
 && /opt/grapy/bin/python -c "import shapely, pyproj, geopandas, torch, torchvision, laspy, h3, matplotlib; assert laspy.LazBackend.detect_available()"

# Non-root, and the uid is fixed rather than assigned. A volume written by uid
# 64198 on one host and read by a differently-numbered user on the next is the
# most common way persisted state becomes unreadable after a redeploy — which
# for us would mean the serving certificate (ADR-016 §3).
#
# <b>A home directory, since ADR-067's MotherDuck.</b> The user had none, and MotherDuck's DuckDB extension
# refuses to initialise without the one HOME names -- *Can't find the home directory at '/home/gisserver'*,
# measured in this image -- which DuckDB's own home_directory setting does not change. It keeps a small
# .duckdb folder there; nothing in it is state, so it is not on the volume.
# <b>Fonts for a feature report laid out as a PDF — ADR-302 §5.3.</b> The engine embeds the family a Word template names, or an
# installed substitute for a missing Office one, so these are the families whose letters are as wide as Office's: Liberation
# for Arial, Times New Roman and Courier New, Carlito for Calibri, Caladea for Cambria — a line breaks where Word breaks it —
# and DejaVu for the symbols a template's tick boxes are (☒, ☐). All four are OFL-1.1 or permissive; each package's
# copyright file travels beside them. <b>And /usr/share/fonts stays empty</b>, checked here rather than trusted: a font there
# is read by the fontconfig inside SkiaSharp's native and kills the server (the reportfonts stage above, D-428).
COPY --from=reportfonts /out/ /opt/graticula/report-fonts/
RUN test -n "$(find /opt/graticula/report-fonts/.fonts -name 'Carlito-Regular.ttf')" \
 && test -s /opt/graticula/report-fonts/licences/fonts-crosextra-carlito.copyright \
 && test -z "$(find /usr/share/fonts /usr/local/share/fonts -type f 2>/dev/null)"

RUN groupadd --gid 64198 gisserver \
 && useradd --uid 64198 --gid 64198 --create-home --home-dir /home/gisserver --shell /usr/sbin/nologin gisserver \
 && mkdir -p /var/lib/graticula /var/lib/graticula-notebooks \
 && chown 64198:64198 /var/lib/graticula /var/lib/graticula-notebooks

# <b>The two things the server writes that are not state, somewhere it may write them.</b> Both
# defaulted to directories beside the binary, under /app, which root owns -- so from the first
# image until v1.0.49 the tile cache logged *Access to the path '/app/tilecache' is denied* once
# and was bypassed for good, and every vector tile was rebuilt on every request. Found on the
# showcase on 2026-09-13, by a tile that answered `x-tile-cache: MISS` three times in a row. Not
# under /var/lib/graticula and not a volume: both are derived data a replacement may lose, and the
# state volume is the one that has to be backed up (HostSettings says why, beside each default).
RUN mkdir -p /var/cache/graticula/tiles /var/cache/graticula/import \
 && chown -R 64198:64198 /var/cache/graticula

WORKDIR /app
COPY --from=build /app ./

# The glyph ranges, and the fonts directory the renderer looks in for faces it does not carry
# compiled in: Noto Sans CJK in a `GLYPHS_CJK=1` image, and whatever a deployment mounts there.
COPY --from=glyphs /out/ ./

# ADR-067 §5.1.4: this architecture's extensions only. DuckDB names its builds amd64 and arm64,
# as Docker names its architectures, so the one argument selects both.
ARG TARGETARCH
COPY --from=build /duckdb-extensions/linux_${TARGETARCH}/ ./duckdb-extensions/linux_${TARGETARCH}/

# ADR-254: this architecture's GDAL for the import reader, with the licences of every package it came from.
COPY --from=build /gdal-out/${TARGETARCH}/ ./importer/gdal/

# ADR-268: this architecture's PDFium for the reader's PDF thumbnails, with its licences.
COPY --from=build /pdfium-out/${TARGETARCH}/ ./importer/pdfium/

# ADR-283 §5.2: this architecture's IfcConvert and usd2glb, each run as a process of its own per model by
# ModelConverters, found on the path. IfcConvert's libraries are beside it, where the converter points it.
COPY --from=ifcconvert /ifc/${TARGETARCH}/ /opt/ifcconvert/
COPY --from=usd2glb /out/ /opt/usd2glb/
RUN ln -s /opt/ifcconvert/IfcConvert /usr/local/bin/IfcConvert && ln -s /opt/usd2glb/usd2glb /usr/local/bin/usd2glb \
 && test -x /opt/ifcconvert/IfcConvert && test -x /opt/usd2glb/usd2glb && test -s /opt/usd2glb/LICENSE-tinyusdz.txt \
 && ! ls /opt/ifcconvert | grep -qi cgal

# <b>The font is redistributed by this image, so its notice travels with it.</b>
# DejaVu Sans is compiled into `Graticula.Render.Skia.dll` rather than sitting beside
# it, which makes the image a redistribution of the font under the Bitstream Vera
# licence — and that licence's obligation is that the copyright notice accompanies it.
# `DEPENDENCY-LICENSES.md` already says the text ships in `tools/fonts`; this is the
# line that makes that true of the artefact somebody actually receives.
COPY tools/fonts/LICENSE-DejaVu.txt ./LICENSE-DejaVu.txt

# <b>MySqlConnector's MIT licence travels with the driver — ADR-208.</b> Its package declares the licence only as an
# SPDX expression and carries no text, so the text and the copyright its nuspec states are in the repository, and the
# build fails if the driver is not in the image beside it.
COPY deploy/LICENSE-MySqlConnector.txt ./LICENSE-MySqlConnector.txt
RUN test -f /app/MySqlConnector.dll && test -s /app/LICENSE-MySqlConnector.txt

# Microsoft.Data.SqlClient's, the same way and for the same reason — ADR-210.
COPY deploy/LICENSE-Microsoft.Data.SqlClient.txt ./LICENSE-Microsoft.Data.SqlClient.txt
RUN test -f /app/Microsoft.Data.SqlClient.dll && test -s /app/LICENSE-Microsoft.Data.SqlClient.txt

# MailKit's and MimeKit's, one text for both, the same way — ADR-400.
COPY deploy/LICENSE-MailKit.txt ./LICENSE-MailKit.txt
RUN test -f /app/MailKitLite.dll && test -f /app/MimeKitLite.dll && test -s /app/LICENSE-MailKit.txt

# <b>The two provider SDKs of Studio's assistant — ADR-346.</b> Anthropic's is Apache-2.0 and its text travels with it;
# OpenAI's declares MIT only as an expression, so its text and copyright are in the repository, as MySqlConnector's are.
COPY deploy/LICENSE-Anthropic.txt ./LICENSE-Anthropic.txt
COPY deploy/LICENSE-OpenAI.txt ./LICENSE-OpenAI.txt
RUN test -f /app/Anthropic.dll && test -s /app/LICENSE-Anthropic.txt && test -f /app/OpenAI.dll && test -s /app/LICENSE-OpenAI.txt

# <b>SQLite's two notices travel with the libraries — ADR-288, D-402.</b> Microsoft.Data.Sqlite is MIT and SQLitePCLRaw (with the native
# e_sqlite3) is Apache-2.0; both declare the licence only as an SPDX expression, so the text and the copyright the nuspecs state
# are in the repository, as MySqlConnector's are, and the build fails if either library is not in the image beside its notice.
COPY deploy/LICENSE-Microsoft.Data.Sqlite.txt deploy/LICENSE-SQLitePCLRaw.txt ./
RUN test -f /app/Microsoft.Data.Sqlite.dll && test -s /app/LICENSE-Microsoft.Data.Sqlite.txt \
 && test -f /app/SQLitePCLRaw.core.dll && test -s /app/LICENSE-SQLitePCLRaw.txt

# <b>The report PDF engine's two MIT notices — ADR-302.</b> OfficeIMO and DocumentFormat.OpenXml state their licence only as an SPDX
# expression; the texts are in the repository and travel beside the engine in `reportpdf/`, with OfficeIMO's own third-party notices.
COPY deploy/LICENSE-OfficeIMO.txt deploy/LICENSE-DocumentFormat.OpenXml.txt ./reportpdf/
RUN test -f /app/reportpdf/OfficeIMO.Word.Pdf.dll && test -s /app/reportpdf/LICENSE-OfficeIMO.txt \
 && test -f /app/reportpdf/DocumentFormat.OpenXml.dll && test -s /app/reportpdf/LICENSE-DocumentFormat.OpenXml.txt \
 && test -s /app/reportpdf/THIRD-PARTY-NOTICES-OfficeIMO.md

# ADR-016 §3's secret volume. Declared so that running without one is a visible
# choice rather than a silent loss of the certificate on every replacement.
VOLUME ["/var/lib/graticula"]

# <b>Where GeoParquet folders may be registered from — ADR-066 §3.</b> Created and owned by root,
# so the server can read it and cannot write it even before a deployment mounts anything over it;
# compose mounts the operator's directory here read-only, which closes the one thing DuckDB's own
# sandbox leaves open — a write inside the folder it may read.
RUN mkdir -p /data/geoparquet
ENV Graticula__StatePath=/var/lib/graticula \
    Graticula__TileCachePath=/var/cache/graticula/tiles \
    Graticula__ImportScratchPath=/var/cache/graticula/import \
    Graticula__Listen=0.0.0.0 \
    Graticula__GeoParquetRoot=/data/geoparquet \
    Graticula__DuckDbExtensions=/app/duckdb-extensions \
    Graticula__Tools__Python=/opt/grapy/bin/python \
    DOTNET_gcServer=1

EXPOSE 8443
USER 64198:64198

# <b>What this image is, for whoever inspects it rather than for whoever pulled it.</b>
# The release workflow passes the git tag and commit; a build from a working tree leaves them
# at `dev`, which is the honest answer for an image nobody released. It matters because
# [ADR-016](../docs/adr/ADR-016-packaging-deployment-upgrade.md) §4b's whole design turns on
# knowing which component is running, and a moving tag like `latest` cannot answer that -- the
# label can, and `docker inspect` reads it without starting anything.
ARG VERSION=dev
ARG REVISION=unknown

LABEL org.opencontainers.image.title="Graticula" \
      org.opencontainers.image.description="An ArcGIS-compatible GIS server over PostGIS." \
      org.opencontainers.image.source="https://github.com/erdinckyildiz/graticula" \
      org.opencontainers.image.licenses="LicenseRef-Graticula-Community-1.1" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"

# No automatic migration. ADR-016 §4b: an old image started by accident must not
# silently rewrite a newer schema, so the entrypoint serves and the operator runs
# `migrate --apply` deliberately.
ENTRYPOINT ["dotnet", "Graticula.Host.dll"]
