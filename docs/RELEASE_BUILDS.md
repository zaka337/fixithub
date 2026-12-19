# MAUI release builds

Built here (self-contained, Release, unpackaged Windows apps; the Azure environment is the default for Release builds):

| Build | Folder | Command |
|---|---|---|
| Windows x64 | `release/win-x64` | `dotnet publish src/FixItHub.Presentation.Client -f net10.0-windows10.0.19041.0 -c Release -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o release/win-x64` |
| Windows ARM64 | `release/win-arm64` | same with `-r win-arm64` |

Install: copy the folder (or its zip) to the target PC and run `FixItHub.Presentation.Client.exe`; nothing needs administrator rights. Choose the server with `FIXITHUB_ENVIRONMENT` (`Local`, `Docker`, `Azure`) or `FIXITHUB_API_URL`.

Android (built, signed APK):

| Build | File | Command |
|---|---|---|
| Android (arm64/x64 APK, API 24+) | `release/android/out/com.companyname.fixithub-Signed.apk` (delivered as `FixItHub_Release_android.apk`) | `dotnet publish src/FixItHub.Presentation.Client -f net10.0-android -c Release -o release/android/out -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=<keystore> -p:AndroidSigningKeyAlias=fixithub -p:AndroidSigningKeyPass=<pw> -p:AndroidSigningStorePass=<pw>` |

The APK is signed with a self-created key (APK Signature Scheme v2/v3 verified with `apksigner verify`). The keystore and its password are kept in `release/android/` (git-ignored, not in the submission). It uses the Azure environment by default (Release); in an emulator set `FIXITHUB_ENVIRONMENT=Local` (the Local file uses `10.0.2.2`, the emulator's address for the host). Install on a phone with `adb install FixItHub_Release_android.apk` or by copying it and allowing installs from unknown sources. **Not run on a device or emulator:** no Android emulator is installed on the build computer, so the APK is verified as built and signed only. To make it compile for Android, `FixItHub.UI` now depends on the `Microsoft.AspNetCore.Components.Web` package instead of the ASP.NET shared framework. iOS and Mac Catalyst need a Mac and are not built.

The release folders are large (about 280 MB each) and are delivered as separate zip files, not inside the source zip.
