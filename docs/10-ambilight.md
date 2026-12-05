# Quiet Ambilight technical notes

Quiet Ambilight is a Tizen .NET service with a separate settings app in
[`ambilight/`](../ambilight/).

## Chosen capture path

The primary path calls `secvideo_api_capture_video_main` from
`libvideo-capture.so.0.1.0`. The library writes 960x540 NV12 into buffers owned by
the service. An unsafe C# sampler reads only perimeter bands through unmanaged
pointers. It does not create a full RGB frame and does not copy the Y/C planes
into managed arrays.

When protected playback returns `rc=-4`, the service can fall back to the TV's
RGB measurement interface in `libvideoenhance.so`. It resolves a complete
`ppi_ve_*`, `ve_*` or `cs_ve_*` family, uses only the reported number of slots,
honours the reported settle time and validates every 10-bit colour. Conditions
are refreshed periodically because inputs and Game Mode may change them.

The output is WLED DRGB over UDP port 21324. Up to 490 LEDs fit in one datagram.
With the four side counts configured, the video-plane sampler averages one zone
per LED. PPI measures small blocks near the physical edges and interpolates
between samples on each side independently. Near-black readings keep nearby
LEDs dark instead of letting adjacent bright points wash them out. Black and
color targets go through the same temporal smoothing.

The PPI measurement rate is lower than the output FPS. The status API reports
the hardware block dimensions, slot count, settle interval, and fresh readings
per second. The TV settings show the number of readings per point per second.
Increasing the point count improves spatial detail but lowers that refresh rate.
The edge layout has small left and bottom insets calibrated on a QN85D to
avoid misreads at the outermost coordinates.

Enable **Filmränder automatisch verfolgen** in the TV or browser settings to
light LEDs around the visible picture during letterboxed or pillarboxed
playback. Quiet Ambilight checks both pairs of edges for matching dark bands
and an active picture. This works with formats such as 21:9, 2:1, 4:3,
and clean 9:16 portrait playback centered on the screen.
Once confirmed, all four sides are mapped to the active picture rectangle.
The two capture paths use the same detector. Hardware RGB probes share existing
measurement slots, with four regular batches between probe batches. Full-frame
content clears the inset after confirmation, while a fully dark scene keeps
the last confirmed layout. The mode is off by default.

**Flächenabtastung (PPI)** cycles through three nearby measurement blocks along
each edge zone. As two samples become a stronger match, the third sample gets
less weight. A coherent change discards history at the measured positions.
PPI applies more temporal smoothing to small changes while preserving the
initial response to large color changes. Area sampling uses the TV's existing
measurement slots. Full-frame video already averages rectangular zones.

## TV settings app and Home Assistant

`ambilight/settings-ui/` is a separate remote-friendly WGT. It launches the
service and uses Tizen trusted MessagePort to configure:

- WLED address and port, LED count per side, start corner and strip direction;
- target FPS, edge depth, sampling stride, brightness, smoothing and HDR;
- MQTT broker, TLS, credentials, topics and Home Assistant Discovery.

Use **Bildschirm-Testbilder anzeigen** on the TV to check the capture and mapping
with solid colors, a thin black border, and individual black sides. Navigate
with Left and Right and exit with Back. The pattern also closes after 30 seconds
without input. The WLED color buttons test the strip directly for two seconds.
**LED-Seiten prüfen** shows red on top, green on the right, blue on the bottom,
and yellow on the left for five seconds. Use it to check the start corner,
direction and LED counts against the actual strip.
**WLED-Verbindung prüfen** queries the configured controller once. It checks
whether WLED receives live data from the TV and shows differences between the
controller's LED count and the configured layout.

Brightness, smoothing and the FPS cap are applied to the running capture
session, so choosing these settings does not discard the detected picture
boundary. Brightness changes fade to the new level.

The API never returns the MQTT password. Saving an empty password preserves the
existing value; clearing it requires the explicit UI option. Configuration is
stored atomically in the service application's private data directory.

Home Assistant discovers an enable switch, brightness/smoothing/FPS controls,
capture backend and actual FPS sensors, WLED connectivity, last error and a
white-test button. This complements rather than replaces Home Assistant's WLED
integration: WLED can still provide normal light controls while the TV service
provides the realtime picture colours.

## Language choice

The theoretical minimum-overhead implementation is a small ARMv7 C service.
Retail firmware may reject a newly built native executable even under UID 0,
so that route must not be assumed. The deployable implementation uses .NET 6
with unsafe pointer arithmetic. Its hot loop is JIT-compiled to ARM code and the
dominant limits remain Samsung's native capture call and PPI settle interval.

## Deployment and validation

- The settings app starts the service. The service manifest sets `on-boot=false`
  and `auto-restart=false`. Both packages require the same signing author for trusted MessagePort.
- The public configuration has `outputEnabled=false`, MQTT disabled, empty WLED
  and broker addresses, and zero LEDs. It does not open capture while disabled.
- It does not scan the network, open a video device or change display settings.
- Installation and replacement must happen only while capture is stopped.
- The build is not evidence of compatibility with a different model or firmware.

Before device installation, inventory the exact TV, verify the symbols and
package/service permissions, then benchmark 960x540, 640x360 and 480x270 without
network output. Keep device logs and configuration under `.local/`.

The 0.2.20 service was tested on a Samsung QN85D with the native YouTube app.
The same 15-second sections of two films were played with the baseline and the
updated service, starting at 0:56 in *Spring* and 2:35 in *Tears of Steel*.
WLED color samples were compared in 50 ms intervals. A large
step meant a change of at least 24 out of 255 in any RGB channel. The number
of large steps changed from 12 to 11 in *Spring* and from 45 to 22 in
*Tears of Steel*. The detected picture crop also changed in the
*Tears of Steel* runs. [Spring](https://www.youtube.com/watch?v=WhWc3b3KhnY) · [Tears of Steel](https://www.youtube.com/watch?v=OHOpb2fS-cM)

The service reported about 43–44 output updates per second in these runs.
In a separate webcam test with solid-color cuts, the wall light reached half
its final color after about 100 ms. At steady black the WLED readback was zero
on all four sides. The SDK build and 25 automated tests passed.

## Sources and licenses

- [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight/tree/bb08808e57bb194461adde3caa61762e9e665510), MIT: video-plane ABI, measurements, PPI fallback and WLED findings.
- [TizenGlow](https://github.com/DuckieOnQuacks/TizenGlow/tree/770b0e73a036e45e6694670de5e462c9b745c0e0), GPL-3.0: research-only compatibility comparison; no source copied.
- [WLED UDP realtime protocol](https://kno.wled.ge/interfaces/udp-realtime/): DRGB packet format and limits.
