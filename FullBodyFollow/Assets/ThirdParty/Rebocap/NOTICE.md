# REBOCAP C# SDK v2

Source: https://doc.rebocap.com/ja/docs/SDK/
Archive: https://doc.rebocap.com/ja/img/files/csharp_sdk_with_demo_v2.zip
Retrieved: 2026-10-28.

Only RebocapWsSdk.cs and rebocap_ws_sdk.dll are included. Demo binaries, avatars and Newtonsoft.Json are not used.
The native DLL is Windows x64 only. UnityCoordinate is selected by the application.
SDK documentation and the bundled example disagree about registration axes; the application requires an explicit value and hardware verification.

The vendor wrapper is retained as supplied. The application retains callback ownership until Close returns and copies all callback data before returning.
