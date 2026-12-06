# ScreenCurtain

Hide your screen from Discord / Google Meet viewers in one key press: black screen, picture,
blur or frozen frame, with automatic triggers, region masks, a panic key and a full dashboard.

This folder is the complete app (all six phases). It has **not yet been built or run on
Windows**: your first build is the first real test. Section 5 says what to check, section 6
says honestly what Windows does not allow.

---

## 1. Build the .exe

1. Install the **.NET SDK** for Windows x64 from https://dotnet.microsoft.com/download
   (choose "SDK", not "Runtime"; version 8 or newer).
2. Unzip this folder somewhere simple, for example `C:\Projects\ScreenCurtain`.
3. Double-click **build.bat**. The first build needs internet (Microsoft build components)
   and takes a few minutes.
4. Your app is `publish\ScreenCurtain.exe`: one self-contained file you can copy to any
   64-bit Windows 10 (version 2004 or newer) or Windows 11 PC.

What build.bat does if something goes wrong:

- It first builds the normal version. If that fails, it automatically builds a
  **compatibility version** (identical, except Mode 2 mirrors the screen with an older, slower
  Windows method) and tells you so.
- Either way the full compiler output is in `build-log.txt`. If the normal build failed, send
  `build-log-first-attempt.txt` to Claude; if both failed, send both files.

If Windows shows a blue "Windows protected your PC" box for build.bat, choose
More info > Run anyway (it appears because the file came from a downloaded zip).

The build prints warning NETSDK1138 on newer SDKs because .NET 8 left Microsoft support on
10 November 2026. It still builds. To move to .NET 10, change `net8.0` to `net10.0` in the two
`TargetFramework` lines of `ScreenCurtain.csproj`.

## 2. First run

Start `ScreenCurtain.exe`. The dashboard opens and a round icon appears near the clock
(possibly behind the `^` arrow; drag it onto the taskbar to keep it in view).

- Green icon = your screen is visible. Red icon with a white bar = the curtain is on.
- Closing the dashboard only hides it. Double-click the tray icon (or start the .exe again)
  to bring it back. Right-click the tray icon for toggle, mode, cover, profile and Exit.

Default hotkeys (change them on the Hotkeys page):

| Keys            | Action                                             |
|-----------------|----------------------------------------------------|
| Ctrl+Shift+F9   | Drop / lift the curtain                            |
| Ctrl+Shift+F10  | Next cover type (solid, image, blur, freeze)       |
| Ctrl+Shift+F11  | Switch between Mode 1 and Mode 2                   |
| Ctrl+Shift+F12  | Panic: curtain down and microphone muted together  |

Emergency lift in Mode 1 if a hotkey ever fails: right-click the curtain > Lift curtain.

## 3. The two modes

Pick the mode by **what you share** in Discord or Meet. This is the one rule that matters:

| You share...                                   | Use    | When the curtain drops                      |
|------------------------------------------------|--------|---------------------------------------------|
| Your **entire screen** (Discord: Screens tab)  | Mode 1 | Your real screen is covered, for you too    |
| The window **"ScreenCurtain Share Window"** (Discord: Applications tab) | Mode 2 | Only viewers see the cover; your screen stays normal |

Mode 2 together with an entire-screen share hides **nothing**: the curtain only covers the
Share Window, and viewers keep seeing your real screen. While the curtain is on in Mode 2 a
small "Curtain ON (Mode 2)" notice at the top of your screen reminds you of this and names the
key that switches to Mode 1 (only you see the notice; it is hidden from screen sharing, and it
can be switched off on the Monitors page).

**Mode 1 - Full Curtain.** A cover window sits on top of your real monitor(s). You do not see
your screen either. Use it when you share your **entire screen**.
Important: if you share a single *window* or a browser *tab*, Discord and Meet capture that
window directly and ignore anything on top of it, so Mode 1 does not hide it. Use Mode 2.

**Mode 2 - Viewer-Only Curtain.** ScreenCurtain opens a window called
**"ScreenCurtain Share Window"** that shows a live copy of one monitor.

1. Switch to Mode 2 (Home page, tray menu, or Ctrl+Shift+F11).
2. In Discord or Meet choose to share a **window** and pick "ScreenCurtain Share Window".
3. Work normally. When you drop the curtain, the Share Window shows the cover while your own
   screen stays exactly as it is.

Rules for the Share Window: keep it open and do not minimize it (viewers would get a frozen
picture; the app restores it if that happens). It may sit behind your other windows; by default
it puts itself there. Its picture size (Monitors page) is the resolution viewers receive.

## 4. Dashboard pages

| Page | What is there |
|---|---|
| Home | Status, big toggle, mode, cover type, profile, live preview of what viewers see |
| Cover | Color, image presets, blur strength, freeze, "Be right back" text, preview |
| Auto Rules | Programs / window-title words that drop the curtain, idle timer, share reminder |
| Masks | Draw permanently covered rectangles on a screenshot; desktop icons and taskbar switches |
| Hotkeys | Rebind keys (with conflict check), mouse side buttons, hold-to-lift, panic |
| Monitors | Which monitors Mode 1 covers, which one Mode 2 mirrors, Share Window size and speed |
| Audio and Notifications | Microphone mute options, notification silencing |
| Profiles | Save / switch / import / export whole configurations |
| Activity Log | When the curtain went on or off and why; clear button |
| General | Start with Windows, start minimized, dark / light theme, reset, exit |

Every change applies at once; there is no Save button. The **Armed / Disarmed** switch at the
top turns all automation (auto rules, idle curtain, masks, notification silencing) off in one
go; hotkeys and the manual toggle always work.

Settings: `%AppData%\ScreenCurtain\settings.json`. Profiles: the `Profiles` folder next to it.
`app.log` there records errors (nothing ever leaves your PC; the app has no network code).

## 5. Test checklist

Work through this top to bottom the first time. If anything fails, note the step and send
`%AppData%\ScreenCurtain\app.log` along with what you saw.

**Start-up**
- [ ] The dashboard opens, all ten pages open without error, dark and light theme both readable.
- [ ] Tray icon is green; closing the dashboard hides it; double-click on the icon reopens it.
- [ ] Starting the .exe a second time just brings the dashboard forward.

**Mode 1**
- [ ] Ctrl+Shift+F9: all chosen monitors go black including the taskbar; again: back.
- [ ] Cover page: color, an image (Fit / Fill / Center), blur, freeze, and the text message
      each look right on the curtain. Ctrl+Shift+F10 steps through the types while it is on.
- [ ] Right-click the curtain > Lift curtain works.
- [ ] Monitors page: untick one monitor; only the others are covered.

**Mode 2**
- [ ] Switch to Mode 2: the Share Window appears and shows a moving copy of your monitor.
      Home page shows which capture method is in use.
- [ ] Drop the curtain: the Share Window shows the cover, your real screen does not change,
      and a "Curtain ON (Mode 2)" notice appears at the top of the mirrored monitor. Mouse
      clicks go through the notice, it shrinks to one line after about 12 seconds, and it is
      neither in the Share Window picture nor visible to viewers.
- [ ] Blur shows a live blurred picture; Freeze holds the last picture.
- [ ] With the Share Window visible on the mirrored monitor there is no endless tunnel (a dark
      "Share Window" placeholder appears instead).
- [ ] Put other windows over the Share Window: the Home preview keeps moving.

**Discord** (second account, a friend, or the stream pop-out)
- [ ] Mode 1 + share **Entire screen**: viewers see the cover when you drop the curtain.
- [ ] Mode 2 + share the **window** "ScreenCurtain Share Window": viewers see your screen,
      then the cover when you drop the curtain, while you keep working normally.
- [ ] Mode 2 + share **Entire screen** (the wrong combination): viewers keep seeing your
      screen, the notice on your screen says so, and the key it names (Ctrl+Shift+F11) switches
      to Mode 1 and covers the real screen at once.

**Google Meet in Chrome** (join the same meeting from a phone)
- [ ] Mode 1 + Present > **Entire screen**: the phone shows the cover.
- [ ] Mode 2 + Present > **A window** > ScreenCurtain Share Window: same as Discord above,
      including with the Share Window behind other windows.

**Automation** (the Armed switch must be on)
- [ ] Auto Rules: add a rule for a program you have open (for example Notepad). Bringing it to
      the front drops the curtain; leaving it lifts the curtain after the delay.
- [ ] Add the title keyword "Incognito", open an incognito window: curtain drops.
- [ ] Idle: set 1 minute, do not touch mouse or keyboard: curtain drops.
- [ ] Disarm: none of the above happens any more. With Discord running and the tool
      disarmed, a "Sharing soon?" reminder appears within about 15 seconds.

**Masks**
- [ ] Draw a mask over the taskbar on the screenshot; move, resize, delete it.
- [ ] Mode 2: the mask appears in the Share Window only (try the Blur style).
- [ ] Mode 1: the mask appears as a patch on your real screen that you can click through.
- [ ] "Hide desktop icons" and "Auto-hide the taskbar" switches work and switch back.

**Safety**
- [ ] Panic (Ctrl+Shift+F12): curtain drops and the microphone is muted (check the Windows
      sound settings or the Audio page).
- [ ] Hold-to-lift on: a short press does not lift the curtain, holding for the set time does.
- [ ] Hotkeys page: click a key box, press a new combination, it works immediately; pressing a
      combination another program owns shows a conflict warning.
- [ ] Assign a mouse side button to "Toggle curtain" and try it.
- [ ] "Mute microphone while the curtain is on" mutes and un-mutes with the curtain.
- [ ] Notification silencing on + Armed: send yourself a message; see section 6, point 3.

**Profiles, log, general**
- [ ] Save "Work call", change several settings, save "Gaming", switch between them from the
      Profiles page and the tray menu. Export one, delete it, import it again.
- [ ] Activity Log lists the curtain events with their triggers; Clear empties it.
- [ ] Start with Windows: sign out and in again; with "Start minimized" only the tray icon appears.
- [ ] Reset to defaults restores everything.
- [ ] Unplug a monitor, rename a cover image file: warnings at most, never a crash.

## 6. What could not be done exactly as asked

1. **Mode 1 cannot hide window or tab shares.** Capture of a single window ignores what is on
   top of it. That is what Mode 2 is for.
2. **Above notification pop-ups (Mode 1): not guaranteed.** Windows draws notifications, the
   Start menu, Alt+Tab, the lock screen and admin prompts in layers ordinary apps cannot cover
   without a signed, specially installed app, which conflicts with "no admin rights". The curtain
   re-asserts itself above all normal windows several times per second.
3. **Do Not Disturb has no official switch for apps.** Windows offers no supported way for a
   program to turn Do Not Disturb on. The fallback used: while armed, ScreenCurtain turns off
   the per-user "notification banners" setting and restores your original value when disarmed,
   at exit, and after a crash. On some Windows versions this only takes effect after a moment
   or after signing out. Turning Do Not Disturb on yourself (Win+N on Windows 11, Action Center
   on Windows 10) is the fully reliable way.
4. **Infinite-mirror effect.** A window cannot be hidden from your own capture while staying
   visible to Discord/Meet. Instead the Share Window keeps itself behind your other windows and
   any part of it that is visible is replaced by a dark placeholder in the picture. While you
   drag windows around, a brief tunnel effect is possible (it updates 4 times per second).
5. **Windows 10 capture border.** In Mode 2, Windows 10 draws a colored border around the
   mirrored monitor on your screen. Only Windows 11 lets apps remove it.
6. **Masks in Mode 1.** They are patches on your real screen, so you cannot see under them
   either, and a "Blur" mask is drawn as a dark patch (a live blur behind a window is not
   possible without hiding the patch from viewers too). In Mode 2 masks are drawn only for
   viewers and Blur is a real blur.
7. **Blur / Freeze in Mode 1** use a screenshot taken at the moment the curtain drops.
   Switching to Blur or Freeze while the curtain is already down shows the solid color until
   the next drop.
8. **Auto rules react just after a window comes to the front**, so viewers may see it for a
   few hundredths of a second. For anything truly private, drop the curtain first.
9. **Microphone mute is done in Windows itself.** Discord or Meet may still show you as
   unmuted while they receive silence.
10. **Google Meet detection for the share reminder** only works while Meet is the selected
    browser tab (Windows only exposes the title of the active tab).
11. **Hidden desktop icons** come back if Windows Explorer restarts.
12. **Speed of Mode 2.** The picture is copied from the graphics card to memory for every
    frame. 30 frames per second at 1080p is the design target; on 4K monitors or slow PCs
    lower the frame rate on the Monitors page. The compatibility build is slower again.
13. **Not run on Windows before delivery.** The C# code compiles here against WPF's reference
    assemblies and every XAML file passed a custom checker, but the real XAML compiler, the
    Windows screen-capture library and all on-screen behavior get their first test on your PC.
    Expect to send back a log or two.

## 7. Project structure

    ScreenCurtain.csproj, app.manifest, build.bat
    App.xaml(.cs)        start-up: creates every part, connects and starts them
    Models/              settings data (AppSettings.cs = everything in settings.json)
    Services/            everything that does work or talks to Windows
      Contracts.cs         the interfaces between the parts (start reading here)
      CurtainEngine.cs     the one place that decides "curtain on or off"
      CurtainService.cs    Mode 1 windows      ShareWindowService.cs  Mode 2 window
      Capture/             screen capture (Windows.Graphics.Capture and GDI fallback)
      InputBindingService  hotkeys, mouse buttons, hold-to-lift
      AutoRuleService, IdleService, ShareReminderService   automatic triggers
      MicService, NotificationSilencer, DesktopService, StartupService
      ProfileService, ActivityLog, TrayService, ThemeService, DashboardService
    ViewModels/          MVVM state; ViewModels/Pages = one per dashboard page
    Views/               windows; Views/Pages = one XAML page per dashboard page
    Controls/            reusable pieces (cover picture, previews, hotkey box, mask editor)
    Themes/              Dark.xaml, Light.xaml (colors), Controls.xaml (control styles)
    Interop/             Windows API declarations
