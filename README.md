# PC Agent and Phone Agent

Two apps that do your repeated work for you, one for Windows and one for Android. Tell them what to do, or show a job once and they do the same for the rest of your list.

| | PC Agent | Phone Agent |
|---|---|---|
| Runs on | Windows 10 and 11 | Android 5 and newer |
| Get it | [PcAgent.exe](https://github.com/DeepakJaggupalli/pc-agent/releases/latest/download/PcAgent.exe) | [PhoneAgent.apk](https://github.com/DeepakJaggupalli/pc-agent/releases/latest/download/PhoneAgent.apk), or from the PC app |

The two apps work on their own. Jobs you teach one are not copied to the other.

## Start on the PC

1. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and download `PcAgent.exe`.
2. Put it in its own folder and open it. Everything it saves goes into a `data` folder beside it, so deleting the folder removes it all. If you switched on "Start PC Agent when I sign in", switch that off first.
3. Go to **Settings** and press **Check what works on this PC**.

The app is not signed, so Windows may ask before it opens a downloaded copy.

## Start on the phone

The easy way is over a USB cable, from the PC app: open **My phone** and follow the three steps. It installs the app and switches on its permissions.

If your company manages the phone, ask its IT team first. Its rules may not allow apps that read the screen and tap for you.

You can also open `PhoneAgent.apk` on the phone itself. Two things may get in the way, because the app comes from outside the Play Store and can tap for you:

- In some countries, India among them, Google Play Protect blocks such apps when they were downloaded with a browser or a chat app. Use the USB way there.
- On Android 13 and newer, the accessibility switch may be grey. Open the app's **App info**, tap the three dots, choose **Allow restricted settings**, and try again.

The first page of the app shows what still has to be switched on.

## Show a job once, repeat it

1. On the PC open **Show and repeat**, on the phone **Teach**. Both have a practice page to try it safely.
2. Start showing, do the job once as usual, for one item. Then press **Done** in the strip at the top of the screen. On the phone you can drag the strip away when it covers something.
3. What you typed or picked becomes the columns of a list. Add the other items one by one, or paste them from a sheet.
4. Press **Do the rest**. It does the second item, asks you to check it, then does the others.

If it guesses wrong about what changes, show it the next item too. It compares the two.

For lists on screen, such as an Approve button on every row, tick **Keep going until there are no more items**. It recognises the next row by what it says, so finished rows may stay, disappear, or disappear late, and it scrolls by itself. Before it presses a button, it checks that the boxes still hold what it typed.

If a button is missing, it stops and asks: try again, I did it, skip this item, or stop. A stopped job continues from the item it reached.

## Tell it what to do

These work without AI, typed or spoken:

| Write or say | What happens |
|---|---|
| `Message Ravi: can we meet at 5` | Shows you the message, sends it, then watches for the answer. The PC uses Teams; the phone uses WhatsApp, Teams or text messages |
| `Read messages from Ravi` | Reads the last messages of that chat |
| `Open chrome and teams` | Opens both |
| `Open chrome, check demo courses` | Opens Chrome and searches |
| `Open my things` | Opens your saved list. The PC puts the windows back in their places |
| `Run Daily report` | Runs a job you taught |

When someone answers, you get **Read out** and **Reply**. On the PC, keep Teams open for this, also in the background. On the phone, it works from the notifications of your chat apps, and you can speak the reply.

Anything else, such as "find three demo courses and compare them", uses Claude. That needs your own key from [platform.claude.com](https://platform.claude.com), which is paid by use.

## Also included

| PC Agent | Phone Agent |
|---|---|
| Opens your windows in the same places when you sign in | Opens your apps and websites after a restart |
| Runs jobs at set times | Runs jobs at set times |
| Tidies a folder by file type, with undo | Quick settings button and assistant key for speaking |
| Reads replies aloud | Reads messages aloud, always or only with headphones, in the language they are written in |
| | Answers "I'm busy" for you, if you switch it on: only people you watch, at most once an hour each |
| | Puts a job on the home screen as an icon |
| | Adds items from text or a CSV file that you share from another app |
| History, summary of the day, backup | History, summary of the day, backup |

## Safety and privacy

- Stop at any time: **Ctrl+Alt+End** on the PC, the **Stop** button or a volume key on the phone. Both also wait while you use the mouse, keyboard or screen yourself, and while a message has popped up over the button they want to press.
- They ask before sending messages, and before the AI presses buttons such as Submit, Delete or Pay. You can change the words and switch this off. The "I'm busy" answer on the phone is sent without asking, so it is off until you switch it on.
- On the phone, the AI may not use payment and banking apps unless you allow it.
- Passwords are never recorded. The job stops and lets you type them.
- Your jobs, lists and history stay on your PC or phone. The AI key is encrypted (on the phone from Android 6).
- Only when you use the AI: the text, and sometimes a picture, of the screen being used is sent to Anthropic.

## Limits

- The PC or phone must be on and unlocked, and it is busy while a job runs: the real mouse, keyboard or screen is used.
- Dragging and swiping are not learned. Scrolling is done by itself.
- Some apps, such as banking apps and games, do not show their buttons to other apps. There only fixed spots on the screen can be repeated.
- A list that is split over several pages is done one page at a time.
- Chat apps are used through their normal screens. If one changes its screen a lot, that part may need an update.
- On the PC, programs that run as administrator cannot be controlled.
- Before Android 7, the phone app can press buttons and fill in boxes, but not tap a bare spot on the screen. Android 5.0 also refuses to let it pick from a drop-down, so there the job asks you to do that step.
- If you switch on Advanced Protection on Android 17, Android does not let apps like this see and tap.
- On Android 5 and 6, keep Chrome and Android System WebView up to date in the Play Store. Filling in web pages could not be tested on those two.
- On a work account, check that your company allows this kind of automation.

## Build and test

GitHub Actions builds both apps and tests them like a person would: on Windows with real windows and Chrome, and on emulated phones from Android 5 to 17. The tests fill in forms, tick off lists and answer messages, then check that every item was done once and in order. Teams and the AI are replaced by stand-ins, and text messages stay inside the emulated phone, so nobody ever gets a message. One test in each app knocks at the real AI service with a made-up key, to see that it can be reached.

```
dotnet publish src/PcAgent -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o out
gradle -p android :app:assembleRelease
```

Pushing a tag such as `v1.1.0` publishes both apps when all tests pass.
