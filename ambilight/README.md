# Quiet Ambilight

Experimental Tizen Ambilight package for the profiled Samsung TV. It consists of a headless .NET
service and a remote-friendly settings WGT. The service reads the decoded video plane into
caller-owned native buffers, calculates perimeter colours without materialising an RGB frame and
sends one WLED DRGB datagram per update.

The settings app starts the service when opened. The default configuration is deliberately inert:
`outputEnabled` and MQTT are `false`, the WLED and broker
addresses are empty, and no capture session is opened. Never commit LAN addresses or credentials.

## Configuration and Home Assistant

The settings app uses Tizen trusted MessagePort. Sign both packages with the same author certificate.
The service checks the sender's app ID. The app configures the WLED
target, LED counts on all four sides, first corner, direction, brightness, smoothing, sampling,
HDR and MQTT. Test buttons can light the complete strip red, green, blue or white before capture is
enabled. Configuration is written atomically to the service application's private data directory.
The MQTT password is never returned by the API and an empty password field preserves the stored
value; the UI also provides an explicit delete option.

On request, the TV app can start a separate browser settings page on LAN port `8799`. It uses a fresh
eight-digit code, exposes no stored MQTT password and stops completely after ten minutes or when the
owner presses the stop button. The LAN listener is off by default. The HTTP diagnostics API remains
bound to loopback and requires its locally generated key. Keep the service package and key private.

With MQTT Discovery enabled, Home Assistant receives an Ambilight switch, brightness, smoothing
and target-FPS controls, backend and actual-FPS sensors, WLED connectivity, last-error status and a
white-test button. WLED's own Home Assistant integration can remain installed for ordinary light
control; Quiet Ambilight takes realtime control only while it is enabled.

## Performance design

- `secvideo_api_capture_video_main` fills reusable 960x540 NV12 buffers.
- The zone sampler reads those unmanaged buffers through ARM pointer arithmetic. It does not call
  `Marshal.Copy`, allocate a frame, encode a file, or decode a PNG.
- Perimeter geometry, output buffers, tone curves and the UDP socket are reused.
- Protected video (`rc=-4`) switches to the guarded `libvideoenhance.so` RGB measurement API. Only
  the slot count and settle time reported by the TV are used.
- PPI measures different positions on successive frames. Smoothing gives small corrections more
  time to settle and keeps the initial response to large colour changes. Area sampling gradually
  downweights outliers and drops old samples only at the positions that detected a coherent cut.
- For up to 490 LEDs, WLED DRGB uses one UDP datagram and a two-byte header.

Before installation, inventory the exact model, firmware, capture symbols, service container and
package permissions as required by the repository workflow.
Pause the capture loop before replacing a running build: killing an in-flight private capture call
has wedged the scaler on other TVs until a power cycle.

## Build

```sh
python3 ambilight/build-settings-wgt.py
~/.dotnet/dotnet build ambilight/QuietAmbilight.csproj -c Release
~/.dotnet/dotnet run --project ambilight/tests/QuietAmbilight.Tests.csproj -c Release
```

The generated service TPK uses the local default certificate and the WGT is unsigned. Both must be
signed for the owner's TV before installation. A partner-level certificate may be required for the
private capture libraries. Soft root does not by itself prove that an unsigned native executable
can run. Install and verify the service before installing the settings WGT; do not replace the
service while a capture call is active.

## Provenance

The capture ABI, PPI fallback design, WLED packet format and several defensive constraints were
adapted from [RitwickVerma/TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight/tree/bb08808e57bb194461adde3caa61762e9e665510),
MIT licensed. This implementation is independent code shaped for Quietizen and direct unmanaged
sampling; see `licenses/TizenAmbilight-MIT.txt` and `docs/provenance.md`.
