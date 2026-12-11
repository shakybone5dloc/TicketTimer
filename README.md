# Ticket Timer

A small, free Windows app for tracking how long you spend on each ticket and what that time is worth. There are no accounts, no subscription, and no features behind a paywall.

## Features

- **Time a ticket:** pick a ticket tag and your hourly rate, then start, pause and save. The clock shows the time and what you've earned as it runs.
- **Ticket tags:** choose a ticket from a searchable list, or type a new name to create it. Each tag gets its own color, picked so no two tags look alike, and remembers the rate it was last billed at.
- **List or calendar:** see your saved time as a list, or switch to the calendar:
  - **Day:** a 24-hour clock ring showing when you worked, colored by tag, with time per tag and each session.
  - **Week:** a time grid with a colored block for each stretch of work, Sunday to Saturday.
  - **Month:** a heat map where busier days are tinted stronger, with a strip of tag colors on each day and a total for each week.
  - Click a day in Week or Month to open it in Day view.
- **Totals:** time and earnings for the day, the week (Sunday to Saturday), the calendar month and all time. In the calendar they follow the day you select.
- **Export** everything to CSV.
- **Continue where you left off:** double-click a logged entry (in the list or the calendar) to keep timing it from its saved time. Saving updates that entry. Or right-click it and choose **Start new session** to start a fresh clock with the same ticket and rate.
- **Set time:** forgot to start the timer? Enter when you actually started (`9:15 am`) or how long you've already worked (`1h 30m`).
- **Mini widget:** a small floating card with the live timer and play/pause and save buttons. Drag it anywhere and keep it on top.
- **Tray icon:** hover to see the running time, or use its menu to start, pause or save.
- **Light, dark or system theme**, in a Material-style design.

Your data stays on your computer, in `%AppData%\TicketTimer\data.json`.

## Download

Grab `TicketTimer.exe` from the [Releases](https://github.com/shakybone5dloc/TicketTimer/releases) page. It's a single standalone file, so there's nothing to install and .NET doesn't need to be on your PC. Run it from anywhere.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```bash
dotnet publish -c Release -o publish
```

This produces `publish\TicketTimer.exe`. To regenerate the app icon after changing its design, run `pwsh tools/make-icon.ps1`.

## Support

Ticket Timer is free and always will be. If it saves you some time and you'd like to say thanks, you can buy me a coffee on Ko-fi. It's appreciated, never expected.

<a href='https://ko-fi.com/E1M12A8W81' target='_blank'><img height='36' style='border:0px;height:36px;' src='https://storage.ko-fi.com/cdn/kofi1.png?v=6' border='0' alt='Buy Me a Coffee at ko-fi.com' /></a>

Found a bug or have an idea? [Open an issue](https://github.com/shakybone5dloc/TicketTimer/issues).
