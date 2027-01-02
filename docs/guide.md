# Winkdeck setup guide

Winkdeck is a Windows companion dashboard for a 1920 × 720 touchscreen. Control the room, follow speech and check your PC while your main screen stays on the task at hand.

## Get started

Upgrading from HQ? Exit HQ from its tray menu first. Unzip Winkdeck into a new folder. Your layout, saved devices and downloaded speech models carry over automatically.

1. Download the [latest Windows x64 release](https://github.com/desigrit/Winkdeck/releases/latest).
2. Extract the **entire ZIP** to a short path such as `C:\Winkdeck`. Keep `Winkdeck.exe`, its libraries and the `backend` folder together.
3. Run **Winkdeck.exe**. Winkdeck looks for the 1920 × 720 screen. Choose your display and **Start in full screen mode** under **Settings > App preferences**. F11 toggles between full screen and a window for this session. Escape closes the current panel.
4. Open **Settings > Tiles**, select a card on the left and use its switch to show or hide it. The middle panel holds its size and settings, with a live preview on the right. When captions are off, tap the pencil beside Settings. Drag a card between its neighbors or into another row. Cards move aside to show where it will land. You can also use the arrow keys on a focused card, or tap two cards to swap them.
5. Drag the side handles to change width or the vertical handles to change height. Tap **Save** to keep your changes. Press Escape or tap the empty space outside a card to cancel. The dashboard adjusts as cards appear and disappear. Home uses spare room for pinned favorites when it can fit another column.
6. In **Settings > Tiles**, resized cards show **Manual** and their dimensions. Choose S, M or L to clear that card's manual size. **Undo** restores it until you close Settings. Your order survives size changes, listening and hiding cards.

The portable build targets Windows 10 version 2004 or newer and Windows 11. It includes .NET, the Windows App SDK and the local caption runtime.

![The layout editor with three cards above five, individual resize handles and a Save button](media/layout.png)

## Everyday use

### Brightness, theme and motion

Tap the sun in the top bar and slide to adjust Winkdeck from 10% to 100% brightness. Tap the sun again, tap outside the slider or press Escape to close it. Winkdeck remembers its own level. Your monitor and room lights stay unchanged.

Winkdeck includes animated icons, touch feedback and transitions. The clock uses a 12-hour format with the date centered below it.

In **Settings > App preferences**, choose **Light** or **Dark** to give Winkdeck its own theme. Choose **System** to follow the Windows app theme. The dashboard and Settings update immediately, and Winkdeck remembers your choice the next time you open it. System is the default.

Dark mode uses a pure black background (#000000) around the charcoal cards.

![The eight-card dashboard in light mode, including GitHub and Azure](media/light.png)

### Audio output and batteries

Tap the speaker or headphones at the top to choose the Windows playback device. The selection leaves the microphone and separate communications role alone. During captions the audio control becomes an icon. Tap the battery to see all connected peripherals that report a charge to Windows. The lowest charge appears on the bar. An empty battery outline without a number means no charge reading is available.

<p align="center">
  <a href="media/audio.png"><img src="media/audio.png" width="49%" alt="Audio output menu with Headphones selected"></a>
  <a href="media/batteries.png"><img src="media/batteries.png" width="49%" alt="Charge levels for the mouse, keyboard and headphones"></a>
</p>

### Live Captions

Open **Settings > Tiles > Live captions** to choose a speech model. The picker shows estimated delay, download size and Sunno’s recommendation for this PC. Winkdeck remembers the choice and asks before downloading a new model. A change during listening takes effect the next time you tap **Listen**.

Whisper Base is the lightweight default. Try **Whisper Small** for a step up in accuracy, **Distil Large v3** for English, or **Whisper Large v3** for multilingual speech and varied accents. Larger models use more memory and can take longer to keep up. **Zipformer** streams English captions.

Winkdeck runs Sunno’s caption engine in a background process. On supported NVIDIA PCs it can reuse the GPU libraries downloaded by Sunno after verifying them against the bundled version. **Settings > Tiles > Live captions** shows the expected device and delay for each model. While listening, **In use** identifies the active model and its actual device, including any fallback to CPU.

Microphone uses your Windows input, PC audio follows playback and Both uses the two default devices. Choose a source before or during listening. Winkdeck remembers the choice.

You can scroll back to the first caption of the session, even after changing audio sources. Scroll up to read at your own pace while new words arrive. Scroll back down near the bottom or tap **Skip to current** to follow live speech again.

**Stop** ends capture, clears text immediately and restores the dashboard. Nothing is recorded. The speech model stays loaded for five idle minutes so a quick restart skips loading. If capture is unavailable, check Windows audio devices and microphone access for desktop apps.

### System tray

Winkdeck runs on the companion display with an icon in the Windows notification area. Click the icon to bring the dashboard forward, or right-click it for **Show Winkdeck**, **Settings** and **Exit Winkdeck**. Closing Winkdeck stops capture and releases the speech process.

### Home

Open **Settings > Tiles > Home**, enter the Bridge’s local IPv4 address, press its physical link button and tap **Pair**. Pin the lights, rooms and zones you want. Tap **Hue Bridge** to change the connection later. Only devices your Hue Bridge exposes appear. Google Home can keep using the same Bridge.

Tap the light name, switch or background to turn a favorite on or off. Swipe anywhere across a dimmable favorite for brightness. Tap the palette beside the percentage or the current scene name for colors and scenes. The app pins the local HTTPS certificate at pairing. Pair again after a Bridge certificate change.

### Shelly power

In **Settings > Tiles > Shelly plug**, enter the local address for one metering plug. Add credentials if required, then tap **Test and save**. Winkdeck reads generation 1 meter 0 or newer switch 0 over the LAN. The graph fills as the app collects readings and keeps a rolling hour in memory. Drag to inspect a reading. Release to return to live watts. Missing readings leave gaps.

The edge starts glowing above 400 W. It stays gold through 500 W, blends into orange at 700 W and reaches red at 900 W. The tip of the graph follows the same colors. The yellow **Live** dot stays steady.

### Now playing

Start media in Spotify, a browser, Media Player or another player that publishes a Windows media session. Windows picks between simultaneous players. Artwork, seeking, skipping and play controls follow the capabilities the player reports.

- For VLC without a Windows session, enable VLC’s Web interface with a password on localhost. Match the port and password in **Settings > Tiles > Now playing**. Winkdeck contacts only `127.0.0.1` for this fallback. Keep the interface restricted to your PC.
- The modern Windows Media Player uses Windows media sessions. Legacy `wmplayer.exe` needs an SMTC provider such as [WmpSmtcBridge](https://github.com/jayfunc/WmpSmtcBridge).

### Weather and System

In **Settings > Tiles > Weather**, search for a city or postal code and select the correct location and units. Tap anywhere in the lower forecast row to toggle the next four hours and the next four days. Weather and location data come from [Open-Meteo](https://open-meteo.com/) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Winkdeck rounds temperatures and groups forecasts into four slots.

In **Settings > Tiles > System**, choose the meters you want to see and preview how they fit above live captions. One style applies to the card and the top bar.

![Inspector with Tide selected and previews of the System tile and caption bar](media/system-settings.png)

| Style | What to look for |
| --- | --- |
| Classic | CPU, GPU and a dashed VRAM trace share a timeline. Download and upload have a separate graph. This is the default. |
| Tide | Each level fills from the bottom to the top. A notch marks the highest reading in the selected window. The Inline row shows ↓ download and ↑ upload with one shared unit. |
| Ridgelines | Each resource has its own colored trace. The latest reading sits at the right edge. |
| Split flap | Individual digits flip as readings change, with a small history line below each number. |
| Tuning scale | CPU and GPU point to the same scale from opposite sides. Smaller marks show earlier highs. |

Tap the time in the card header to cycle through **30 s**, **60 s**, **5 m**, **1 h** and **24 h**, or jump to a range in Settings. Winkdeck samples once a second and keeps a rolling day in memory while it runs. The hour view uses 10-second averages and the day view uses four-minute averages. The latest reading stays live. Gaps show when the PC was asleep.

VRAM uses installed dedicated memory as 100%. On a 48 G GPU, 7.5 G fills 15.6% of the scale. Unavailable counters show N/A.

Tap a reading on the **System** card to open it. Tap the chart, use the back arrow or press Esc to return. While captions are running, the same details open below the meter strip.

* **CPU** shows load per physical core, clock speed, package watts and the busiest app.
* **GPU** shows 3D, compute, video decoding and encoding, plus the busiest app. Power and temperature appear when the driver reports them.
* **VRAM** shows dedicated memory in use, free space and the largest app allocations. Shared system memory has a separate readout.
* **Network** mirrors downloads and uploads around a common baseline. The totals cover the selected period. Top app uses combined traffic across interfaces.

Choose **Peak** to see the original readings and app activity at the highest load in the selected period. For Network, the peak uses download and upload combined. Choose **Now** to return to live readings. Winkdeck keeps this history in memory. Closing the app clears it.

### GitHub

Sign in to [GitHub CLI](https://cli.github.com/) with `gh auth login` on this PC. The card checks GitHub Actions every 30 seconds for your six most recently pushed repositories, or every 15 seconds while a run is active. Tap a run to see it on GitHub. To follow one repository, enter `owner/repository` under **Settings > Tiles > GitHub** and tap **Save**. Clear the field to return to the automatic list.

When a build starts, golden lights travel along the branches and around the edge of the card. Once the last running build finishes, the border briefly glows mint for success or coral for failure. Queued runs stay still.

The line in the GitHub header shows your estimated remaining monthly compute. It starts full and green. As you use the allowance, the ring moves left through gold to red-orange. Winkdeck checks your personal Free or Pro account every 15 minutes, even when you pin one repository.

To enable the line, run `gh auth refresh -h github.com -s user` and review GitHub’s authorization prompt. This CLI scope also grants profile access. Winkdeck reads the plan, repository visibility and usage reports. Without billing access the build list and calendar still work.

GitHub groups several discounts together. Winkdeck estimates compute from private runner charges and eligible sandbox usage. If the estimate differs from [GitHub Billing](https://github.com/settings/billing), open **Settings > Tiles > GitHub > Compute allowance**. Enter the dollar amount used under **Actions > Included usage > Compute** and tap **Match billing**. Winkdeck counts subsequent changes from there. The adjustment expires at the start of the next UTC month. **Use API** clears it sooner.

<p align="center">
  <a href="media/build-passed.png"><img src="media/build-passed.png" width="49%" alt="A passed build with a mint check and glow"></a>
  <a href="media/build-failed.png"><img src="media/build-failed.png" width="49%" alt="A failed build with a coral cross and glow"></a>
</p>

The calendar and contribution total cover the current week and the previous 11 weeks across the signed-in account’s repositories. Each column starts on Sunday. Resizing the card keeps all 12 weeks in view. Winkdeck refreshes the calendar every ten minutes through the CLI. Turning the card off in Settings stops polling.

### Azure

Tap **Connect Azure** or open **Settings > Tiles > Azure** and choose **Sign in with Microsoft**. Pick the subscription to display if you have more than one. Winkdeck remembers your selection and only opens Microsoft sign-in when you ask.

Winkdeck checks the directories linked to the account. For Visual Studio credits, sign in with the account you used to activate the benefit. If a directory needs additional verification, tap its sign-in button. To open a specific directory, enter its **Directory (tenant) ID** from Microsoft Entra ID and tap **Use directory**.

For [Visual Studio offers](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/understand-cost-mgt-data), Cost Management shows usage before credits. The amount due can be lower.

The large amount shows this month’s estimated cost in the subscription’s billing currency. Each day stacks costs by the Azure **Project** tag. Untagged charges use their resource group, or **Unassigned** if neither is available. Hover for the total, or tap a day to see each project’s name, color and cost. Use the arrows to move between days. Credits extend below the baseline.

Winkdeck checks costs every four hours and when a new UTC calendar month starts. Open **Settings > Tiles > Azure** to see when the data was updated or to refresh it manually. A small indicator appears in the header during a refresh. If Azure asks Winkdeck to wait, the card keeps the last chart and marks it **Saved**. Settings shows when Winkdeck will retry. The wait applies to manual refreshes too.

Windows protects the saved chart and retry time for your user account. Both survive a restart. Switching accounts or subscriptions, or disconnecting Azure, clears the saved data. Hiding the card pauses requests.

The bottom row shows the bill for the previous month, including paid invoices. If [Azure Billing](https://learn.microsoft.com/en-us/rest/api/billing/invoices/list-by-billing-subscription) has no matching invoice or your account can only read [Cost Management](https://learn.microsoft.com/en-us/rest/api/cost-management/query/usage), the row says **cost** and shows the previous month’s usage charges.

Tap that row to change subscriptions, refresh or disconnect. Hiding the card stops polling. **Disconnect** clears the selected account, subscription and amounts from Winkdeck.

## Garmin

Open **Settings > Tiles > Garmin**. Create a [Personal API key in Garmin Connect](https://connect.garmin.com/app/settings/personalApiToken), paste it into the masked field, and select **Connect Garmin**. Winkdeck verifies the key with a read of this month’s activities before saving it. Each Windows user connects their own account.

Tap the month title to alternate between this month and last month. Mint highlights show the local dates of recorded workouts. Consecutive dates share a highlight. A short line marks today.

Tap a highlighted date for **Workout**. The chart marks your average heart rate with a dashed line and your peak with a dot. A counter beside the activity name cycles through multiple workouts. Tap **Day** for steps, sleep score, average stress, resting heart rate, weight and fitness age. A date without a recorded workout opens **Day** directly. Tap the date in the upper left to return to the same month.

Weight uses the latest weigh-in on the selected date. Choose kg or lb in Garmin settings. Fitness age is Garmin’s latest estimate as of that day. A missing measurement stays blank or shows **No data**.

Winkdeck checks the displayed calendar every 15 minutes while it is visible. Use **Refresh** in Garmin settings to check sooner. Only opening a workout downloads its activity file. Winkdeck reads the heart-rate samples in memory and discards the file. Opening **Day** requests that date’s daily readings. Hiding the tile stops refreshes and clears those readings.

Windows protects the key for your account in `Garmin.key` beside your settings. Use **Replace key** to renew it or **Disconnect** to remove it and clear the calendar. You can also [revoke a key in Garmin Connect](https://developer.garmin.com/gc-developer-program/personal/personal-faq/).

## Data and connections

New installations store settings in `%LOCALAPPDATA%\Winkdeck\settings.json`. Upgrades keep using `%LOCALAPPDATA%\HQ` for settings and speech models. Device passwords and the Hue key use Windows data protection for the current account. Location queries go to Open-Meteo. The model is downloaded on demand. Audio and captions stay on the PC. The dashboard communicates with its speech process over private pipes.

## Development

The build restores the local LottieGen tool and compiles the animations in `src/HQ/Motion` into native WinUI visuals under `obj`. Edit the JSON sources to change these animations.

The icon sources are in `build/brand`. To change the artwork, run `node build/icon.cjs` with sharp 0.35.5 available. It produces the Windows icon, the Settings face and the README logo. The standard build uses the checked-in assets.

Use a Windows machine with the .NET 9 SDK, a Windows 10 or 11 SDK, and PowerShell 7. The application targets .NET 8. The runtime script verifies a pinned [Sunno release](https://github.com/desigrit/sunno/releases/tag/v1.0.99.0) and extracts only its backend. See the [Sunno licence](../engine/LICENSE.Sunno.txt) and [third-party notices](../engine/NOTICE.Sunno.md). In the portable package, both files are in the backend directory.

```powershell
dotnet run --project tests/HQ.Tests.csproj -c Release
dotnet publish src/HQ/HQ.csproj -r win-x64 -c Release -o artifacts/win-x64
./build/engine.ps1
./build/package.ps1
```

The Windows workflow builds the x64 dashboard and checks the layout and tray controls on an isolated runner. Main also produces the versioned x64 ZIP used in releases.

The manual workflow offers optional transcription and model lifetime tests. They are off by default.
