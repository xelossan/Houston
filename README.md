# Houston

Runs several [Apollo](https://github.com/ClassicOldSong/Apollo) instances side by side on Windows, so
that several devices can each be a screen of their own at the same time, streamed through
[Artemis](https://github.com/ClassicOldSong/moonlight-android) or Moonlight.

One Apollo instance streams one virtual display. A second screen therefore needs a second
instance: its own port, its own name, its own pairings. Apollo can do that, but its service starts
only the first one. Houston starts the others, watches them and starts them again should they stop,
and shows them all in one window and in a panel in the notification area.

## Running

Download a build from [Releases](https://github.com/xelossan/Houston/releases):

- `Houston-setup-x64.exe` — installer: installs into Program Files for all users (Houston runs with
  administrator rights, so its executable belongs where only administrators can change it), adds a
  Start menu shortcut and an uninstaller. Needs the
  [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- `Houston-win-x64.exe` — portable, a single file that needs nothing installed,
- `Houston-win-x64-needs-dotnet10.exe` — portable, small, needs the .NET 10 Desktop Runtime.

Installing through winget from a self-hosted source is described in
[deploy/winget-source](deploy/winget-source/README.md).

Or build and install it from the repository with `tools\install.ps1`: it publishes Houston, copies
it to `C:\Program Files\Houston`, adds it to the Start menu and starts it (one administrator prompt).

## Usage

1. **Add instance** in Houston's window. The name is what Artemis shows for the host; the port is
   picked 1000 above the previous instance (48989 for the second, 49989 for the third…). The new
   instance takes its settings and app list from the main one, and its web UI uses the same login.
2. In Artemis on the device: **Add PC manually** with the address shown on the instance's card,
   e.g. `192.168.1.20:48989`. Several instances on one PC are not always discovered automatically,
   so add them by address.
3. Artemis shows a PIN: **Pair** on the instance's card opens its PIN page.
4. Start the stream. Each instance creates its own virtual display, so every device is a separate
   screen; arrange them in Windows' display settings as with physical monitors.

The **main instance** is Apollo's own Windows service (`ApolloService`, port 47989) and Houston leaves
it to Windows; its card can start and stop the service. Each additional instance is a
`sunshine_N.conf` in Apollo's config folder, next to `sunshine.conf`; instances set up by hand that
way are listed as well.

- **Start with Houston:** the instance is started whenever Houston starts (at sign-in by default).
- **Stop / Restart:** Apollo is asked to quit the way Windows asks it at sign-out, so it removes its
  virtual display; it is ended forcibly only if it does not quit within 20 seconds.
- **Quitting from Apollo's own tray icon** leaves the instance stopped. A crashed instance is
  started again; after 4 starts within 2 minutes Houston gives up and says so.
- **Exiting Houston** leaves the instances running; the next Houston takes them over.
- **Remove instance** deletes its configuration, app list, log and pairings.

### Connecting through USB

A device can stream over a USB cable instead of Wi-Fi: connect it and turn on USB tethering on it
(Android: Settings → Network → Hotspot & tethering). Then, on the instance's card, **⋯ → Connect
through USB…** and choose the device's network adapter. Houston then:

- **keeps the PC's address on that cable fixed.** The device gives the PC a different address every
  time tethering is turned on; Houston sets the one it got as a fixed address, without a gateway, so
  the address added in Artemis stays valid and the PC's internet does not go through the device.
- **closes the instance's ports on every other address** (two firewall rules, group "Houston").
  Artemis tries the Wi-Fi address it finds on its own first and uses it whenever it answers; once it
  does not, Artemis goes to the address added by hand.
- **watches the device.** Should it stop answering while plugged in, Houston asks it for an address
  again: if it moved its tethering to another network, Houston takes the new address and the card
  says to add the PC again in Artemis.

In Artemis, add the PC by the address the card shows (it adds to the PC already paired, no new PIN
needed). Choosing **Any network** again gives the adapter back to the device's addressing and
removes the firewall rules.

## How it works

- **SYSTEM rights.** Apollo needs to run as SYSTEM in the user's session to capture UAC prompts and
  the lock screen. Houston, which runs as administrator, starts it as a child of the session's
  `winlogon.exe` (`PROC_THREAD_ATTRIBUTE_PARENT_PROCESS`), so it inherits winlogon's SYSTEM token,
  and no job object: Apollo starts the browser and apps with `CREATE_BREAKAWAY_FROM_JOB`, which
  fails inside a job that does not allow it, such as the one Task Scheduler runs Houston in. No
  PsExec or other helper is needed. Should that fail, Apollo is started as administrator and the
  card says so.
- **Web UIs.** Apollo's login cookie belongs to a host name whatever the port, so two web UIs open
  at `localhost` log each other out. Houston opens the main instance at `localhost` and each
  additional one at a loopback address of its own (`127.0.0.2` for `sunshine_2.conf`…); the
  browser asks once to accept each one's certificate. Apollo's own tray icon still opens `localhost`.
- **Administrator rights without prompts.** Houston registers a scheduled task, `Houston`, that
  starts it elevated: at sign-in, and whenever Houston is opened from the Start menu (a Houston
  started without elevation hands over to the task). Windows asks only the first time.
- **Telling instances apart.** Every Apollo process is matched to an instance by the configuration
  file on its command line.
- **Clean stop.** Apollo quits cleanly when its hidden session window gets `WM_ENDSESSION`. Windows
  does not let an administrator post to a SYSTEM process's window, so a copy of Houston started as
  SYSTEM posts it.

Houston's settings and log: `%APPDATA%\Houston`.

## Limitations

- Audio: every instance that streams audio switches Windows' default output while it streams.
  For devices that are only screens, turn **Stream audio** off when adding the instance (Apollo's
  `stream_audio = disabled`; for the main instance: its web UI, Audio/Video). New instances follow
  the main instance's setting.
- Do not turn on Apollo's "isolated virtual display" option with several instances: each would move
  its own virtual display to the bottom right of the layout, and they would keep rearranging.
- Artemis and Moonlight may not discover the additional instances on their own; add them by address.

## Layout

- `src/Houston.Core` — configuration files, ports, instance planning and the restart logic; no
  Windows dependencies.
- `src/Houston` — the WPF application: starting Apollo as SYSTEM, finding its processes, the window
  and the tray panel.
- `tests/Houston.Tests` — `dotnet test`.
