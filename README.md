# Quiet Ambilight

Quiet Ambilight sends colors from a compatible Samsung Tizen TV directly to a WLED strip. It includes a Tizen service, a settings app for the TV remote, temporary browser configuration, and MQTT Discovery for Home Assistant.

The service samples the picture edges and can follow the active image inside letterbox and pillarbox bars. Area sampling suppresses isolated highlights, and small color changes fade more gradually. A black picture fades to zero.

## Build

From the repository root, use Python 3 and the .NET 10 SDK:

```sh
dotnet run --project ambilight/tests/QuietAmbilight.Tests.csproj -c Release
python3 ambilight/build-settings-wgt.py
dotnet build ambilight/QuietAmbilight.csproj -c Release
```

The Python step generates the settings WGT and a local diagnostic key in `.local/artifacts/`. Run it before building the service so the TPK can include the key. Keep the key and the locally built packages private.

Use your own Samsung TV certificate profile and sign both packages with the same author certificate. Install the service TPK first and then the settings WGT through an authorized developer connection. Open Quiet Ambilight, enter your WLED address and LED counts, and use **LED-Seiten prüfen** to check the strip layout before enabling capture. Disable capture before upgrading the service. [Samsung TV SDK](https://developer.samsung.com/smarttv/develop/getting-started/setting-up-sdk/installing-tv-sdk.html) · [Samsung Tizen .NET deployment](https://developer.samsung.com/tizen/Smart-TV/Quickstarts/Creating-an-application.html)

## Compatibility

Service version 0.2.20 was tested on a Samsung QN85D with Tizen 9.0. Availability of the TV's color sampling varies with model, firmware, app and input. Read the [technical notes](docs/10-ambilight.md) for the capture design, settings and playback test results.

## Sources and license

The Ambilight component originated in Opt-quiet-tizen and retains the MIT notices. The video-plane interface and WLED findings were informed by TizenAmbilight. TizenGlow served as a separate compatibility reference. [Opt-quiet-tizen](https://github.com/minicmExtreme9/Opt-quiet-tizen) · [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight) · [TizenGlow](https://github.com/DuckieOnQuacks/TizenGlow)

See the [MIT license](LICENSE) and [TizenAmbilight notice](licenses/TizenAmbilight-MIT.txt). The integrations use the [WLED realtime protocol](https://kno.wled.ge/interfaces/udp-realtime/) and [Home Assistant MQTT Discovery](https://www.home-assistant.io/integrations/mqtt/#mqtt-discovery).
