# PC Agent

A Windows app that does your PC work for you. Tell it what to do, or show it a job once and it does the same job for the rest of your list.

## Start

1. Download `PcAgent.exe` from [Releases](https://github.com/DeepakJaggupalli/pc-agent/releases/latest). It needs Windows 10 or 11 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Put it in its own folder and open it. Everything it saves goes into a `data` folder beside it, so deleting the folder removes it all. If you switched on "Start PC Agent when I sign in", switch that off first.
3. Go to **Settings** and press **Check what works on this PC**.

The app is not signed, so Windows may ask before it opens a downloaded copy.

## Show a job once, repeat it

1. Open **Show and repeat** and press **New**. To try it safely, press **Open a practice form**.
2. Press **Show me the job**, do the job once as usual, then press **Done** in the strip at the top of the screen.
3. What you typed or picked becomes the columns of a list. Add the other items, or press **Paste from Excel**.
4. Press **Do the rest**. It does the second item, asks you to check it, then does the others.

If it guesses wrong about what changes, press **Show it a second time** and do the next item yourself. It compares the two.

For lists on screen, such as an Approve button on every row, tick **Keep going until there are no more items**. It recognises the next row by what it says, so finished rows may stay, disappear, or disappear late. Before it presses a button, it checks that the boxes still hold what it typed.

If a button is missing, it stops and asks: try again, I did it, skip this item, or stop. A stopped job continues from the item it reached.

## Tell it what to do

These work without AI:

| Write or say | What happens |
|---|---|
| `Message Ravi: can we meet at 5` | Opens the Teams chat, shows you the message, sends it, then watches for the answer |
| `Read messages from Ravi` | Shows the last messages of that chat |
| `Open chrome and teams` | Opens both |
| `Open chrome, check demo courses` | Opens Chrome and searches |
| `Open my things` | Opens your saved windows in their places |
| `Run Daily report` | Runs a job you taught |

When someone answers, a pop-up offers **Read out**, **Reply** and **Ignore**. Keep Teams open for this. It can be behind other windows or minimised. When Teams is closed, the app can only go by its pop-ups, which is less reliable.

Anything else, such as "find three demo courses and compare them", uses Claude. That needs your own key from [platform.claude.com](https://platform.claude.com), which is paid by use. Add it in **Settings**.

## Also included

- Opens your windows in the same places when you sign in to Windows. For a browser, it saves the page in front of each window. To get all tabs back, switch on "Continue where you left off" in the browser and put only the browser in the list
- Runs taught jobs on a schedule
- Tidies a folder by file type, with undo
- History of what it did, and a summary of the day
- Backup and restore of your jobs and settings

## Safety and privacy

- **Ctrl+Alt+End** stops everything. It also waits whenever you touch the mouse or keyboard.
- It asks before sending messages, and before the AI presses buttons such as Submit, Delete or Pay. You can change the words and switch this off.
- It checks the name on the Teams chat before typing and again before sending.
- Passwords are never recorded. It stops and lets you type them.
- Your jobs, list and history stay on your PC. The AI key is encrypted for your Windows account.
- Only when you use the AI: the text, and sometimes a picture, of the window being used is sent to Anthropic.

## Limits

- The laptop must be on and unlocked. The app uses the real mouse and keyboard, so you cannot use them for something else meanwhile.
- It cannot control programs that run as administrator.
- Dragging with the mouse is not learned.
- A list that is split over several pages is done one page at a time.
- Teams is controlled through its normal window. If Microsoft changes that window, the Teams part may need an update.
- On a work account, check that your company allows this kind of automation.

## Build and test

GitHub Actions builds the app and tests it on Windows. The tests act like a person: they fill in forms, tick off lists and use slow web pages in Chrome, then check that the app repeats the work correctly. Teams is tested with a stand-in window, so nothing is ever sent.

```
dotnet publish src/PcAgent -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o out
out\PcAgent.exe --selftest results
```

Pushing a tag such as `v1.0.1` publishes a release when all tests pass.
