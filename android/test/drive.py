"""Acts like a person on an Android phone: taps and types on the screen, shows the app a job once, and checks that it repeats it correctly."""
import base64, json, os, re, shlex, subprocess, sys, threading, time, traceback
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote

OUT = os.environ.get("OUT", "phone-test"); os.makedirs(OUT, exist_ok=True)
PKG = "app.phoneagent"; results = []; APK = sys.argv[1] if len(sys.argv) > 1 else "app-check.apk"
PARTS = {"forms": ["sees_the_screen", "repeats_a_form", "starts_from", "takes_a_shared", "compose_form", "repeats_on_a_web_page", "carries_out", "reaches_the_ai", "shows_its_pages", "is_set_up", "the_published"],
         "lists": ["approves_a_list", "learns_from_two", "presses_every", "stops_at_once", "waits_while", "ignores_a_crash"],
         "apps": ["modern_list", "compose_list", "repeats_in_chrome", "waits_for_messages", "follows_simple", "understands_plain", "replies_to", "answers_for", "sends_a_text", "types_a_text"]}
only = PARTS.get(os.environ.get("PART", ""), [os.environ["PART"]] if os.environ.get("PART") else [])

def adb(*a, timeout=60):
    r = subprocess.run(["adb", *a], capture_output=True, timeout=timeout)
    return (r.stdout + r.stderr).decode("utf-8", "replace")
def sh(line, timeout=60): return adb("shell", line, timeout=timeout)
SDK = int(sh("getprop ro.build.version.sdk").strip() or 0)

def say(line):
    print(line, flush=True)
    with open(f"{OUT}/results.txt", "a", encoding="utf-8") as f: f.write(line + "\n")

asked = 0
def call(cmd, a="", b="", timeout=60):
    global asked
    q = shlex.quote
    for _ in range(4):
        asked += 1
        out = sh(f"am broadcast -f 0x10000000 -n {PKG}/.TestReceiver --es cmd {q(cmd)} --es a {q(a)} --es b {q(b)} --es n {asked}", timeout)
        m = re.search(r'data="([A-Za-z0-9+/=]*)"', out); n, _, text = base64.b64decode(m.group(1)).decode("utf-8", "replace").partition(" ") if m else ("", "", "")
        if n == str(asked): break
        # Android 5 now and then loses an answer, or gives the one to another question. Asking again does no harm where nothing is changed.
        if cmd not in ("screen", "state", "practice", "log", "job", "chats", "parse"):
            if m: return ""
            break
    if n != str(asked): raise RuntimeError(f"no answer to {cmd}: {out[-600:]}")
    if text.startswith("ERROR"): raise RuntimeError(f"{cmd}: {text[:900]}")
    return text
def state(): return json.loads(call("state"))
def wait(what, test, seconds=20, every=0.5):
    end = time.time() + seconds
    while True:
        try: v = test()
        except (RuntimeError, subprocess.TimeoutExpired) as e: v = None; err = e
        if v: return v
        if time.time() > end - seconds * 0.7: crashed()
        if time.time() > end:
            shot("late")
            try: say("      windows: " + "; ".join(f'{w["type"]} {w["app"]} {sum(x["seen"] for x in w["nodes"])} of {len(w["nodes"])} seen {list(dict.fromkeys(x["name"][:40] for x in w["nodes"] if x["seen"] and x["name"]))[:9]}' for w in windows() if w["app"] != "com.android.systemui")[:900])
            except Exception as e: say(f"      windows: {e}")
            raise AssertionError(f"waited {seconds} s for {what}")
        time.sleep(every)

def crashed():
    """Closes "Messages has stopped" and the like, which happens now and then on a busy test computer."""
    try:
        for w in windows():
            if w["app"] != "android": continue
            b = next((x for i in ("aerr_wait", "aerr_close", "button1") for x in w["nodes"] if x["id"] == i), None); words = [x["text"] for x in w["nodes"] if x["text"]]
            if b and any("stopp" in t or "respond" in t for t in words): say(f"      closed: {words[:3]}"); touch(*centre(b)); time.sleep(1); return
    except (RuntimeError, subprocess.TimeoutExpired): pass

# ---- eyes and fingers of the person ----

def windows(): return json.loads(call("screen"))
def ours(w): return w["type"] == 4 or w["app"] == PKG and w["type"] not in (1, 2)
def find(name, own=False, cls=None, n=0, contains=False):
    """Something visible with this name: in the app, or with own=True in Phone Agent's strip and questions."""
    hits = []
    for w in windows():
        if ours(w) != own or w["type"] == 2: continue
        for x in w["nodes"]:
            words = [x["name"], x["text"], x["label"], x["id"]]
            if x["seen"] and (cls is None or x["cls"] == cls) and any(name.lower() in t.lower() if contains else t == name for t in words): hits.append(x)
    taps = [x for x in hits if x["tap"]] or hits
    return taps[n] if len(taps) > n else None
def touch(x, y): sh(f"input tap {x} {y}")
def centre(x): l, t, r, b = x["box"]; return (l + r) // 2, (t + b) // 2
def tap(name, own=False, seconds=15, pause=1.0, **k):
    look = lambda: find(name, own, **k); x = wait(f'"{name}"', look, seconds)
    if not own and covered(x): x = wait(f'"{name}"', look, seconds)
    touch(*centre(x)); time.sleep(pause)
def covered(x):
    """Taps the strip to send it to the other side when it is in the way, like a person would."""
    for w in windows():
        n = w["nodes"]
        if ours(w) and any(b["name"] in ("Done", "Stop") for b in n) and n[0]["box"][3] - n[0]["box"][1] < 300 and n[0]["box"][1] - 5 < centre(x)[1] < n[0]["box"][3] + 5:
            touch(*centre(next(b for b in n if b["cls"] == "TextView"))); time.sleep(0.8); return True
def type_text(s): sh("input text " + shlex.quote(s.replace(" ", "%s"))); time.sleep(0.8)
def swipe_up():
    w, h = size(); sh(f"input swipe {w//2} {int(h*0.72)} {w//2} {int(h*0.4)} 400"); time.sleep(1.2)
def size(): m = re.findall(r"(\d+)x(\d+)", sh("wm size")); return int(m[-1][0]), int(m[-1][1])
def shot(name):
    data = subprocess.run(["adb", "exec-out", "screencap", "-p"], capture_output=True, timeout=40).stdout
    if data[:4] == b"\x89PNG": open(f"{OUT}/{SDK}-{name}.png", "wb").write(data)

def page(name):
    for i in range(3):
        call("open", name); time.sleep(1.5)
        try: return wait("the practice page", lambda: find("Practice") or find("Order 101") or find("Full name"), 20 if i == 2 else 7)
        except AssertionError:
            # Another app that was still opening may have come in front of it.
            if i == 2: raise
def teach(name, second=False):
    if not second: call("teach", name)
    wait("the strip", lambda: find("Done", own=True), 15); time.sleep(0.6)
def done(second=False):
    tap("Done", own=True); wait("the question after showing", lambda: find("Show the 2nd one", own=True), 15)
    tap("Show the 2nd one" if second else "That's enough", own=True)
def job(name): return json.loads(call("job", name))
def steps(name): return [f'{s["kind"]} {s["text"]} {(s.get("target") or {}).get("name", "")} [{s["follow"]}]' for s in job(name)["steps"]]
def finish(seconds=90, answers=("Yes, do the rest",)):
    """Waits until the job is over, pressing the expected buttons and stopping at any other question."""
    end = time.time() + seconds; asked = []
    time.sleep(1.5)
    while True:
        st = state()
        if not st["busy"]:
            # The answer comes a moment after the job has ended.
            for _ in range(10):
                if st["answer"]: break
                time.sleep(0.3); st = state()
            return st["answer"]
        for w in windows():
            if not ours(w): continue
            names = [x["name"] for x in w["nodes"] if x["seen"]]
            b = next((x for x in w["nodes"] if x["seen"] and x["name"] in answers and x["cls"] == "Button"), None)
            if b: touch(*centre(b)); time.sleep(0.8)
            elif any(n.startswith("I'm stuck") or n in ("Shall I do this?", "Is this OK?", "Is this the right list?") for n in names): shot("stuck"); raise AssertionError("ASKED " + " | ".join(names)[:500])
        if time.time() > end: shot("slow"); raise AssertionError(f'not finished after {seconds} s: {st["status"]}')
        time.sleep(0.7)
def practice(): return [x for x in call("practice").split("\n") if x]
def equal(got, want, what="result"):
    if got != want: raise AssertionError(f"{what}\n      got:    {got}\n      wanted: {want}")
def home(): sh("input keyevent 3"); time.sleep(1)

tests = []
def test(f): tests.append(f); return f

# ---- the tests ----

@test
def sees_the_screen():
    page("Form"); x = find("Full name"); assert x and x["edit"], "the box is not recognised"
    assert find("Save order")["cls"] == "Button"; shot("form")

@test
def repeats_a_form():
    page("Form"); sizes = SDK > 21
    if not sizes:
        # Android 5.0 does not let other apps press the choices of a drop-down. While showing a job, the owner can still do it.
        teach("Choice"); tap("Small"); tap("Large"); wait("the advice", lambda: find("Tap it once more", own=True, contains=True), 6); tap("Large")
        wait("the choice", lambda: find("Large") and not find("Medium"), 6); time.sleep(1); tap("Cancel", own=True); page("List"); page("Form"); say("      left out when repeating: the choice in the drop-down")
    teach("Orders"); tap("Full name"); type_text("Asha Rao"); tap("City"); type_text("Hyderabad")
    if sizes: tap("Small"); tap("Large")
    tap("Save order"); time.sleep(1.5); shot("teach-form"); done()
    say("      steps: " + "; ".join(steps("Orders")))
    rows = ["Ravi Kumar, Pune, Medium", "Meena Iyer, Chennai, Small", "John Paul, Kochi, Large"] if sizes else ["Ravi Kumar, Pune", "Meena Iyer, Chennai", "John Paul, Kochi"]
    call("rows", "Orders", "\n".join(rows))
    page("Form"); call("run", "Orders", "2"); time.sleep(2); shot("run-form"); finish()
    equal(practice(), [r + (", plain" if sizes else ", Small, plain") for r in rows], "saved orders")

@test
def starts_from_its_own_page():
    """The way a person tries it: practise once, press Done, add an item on the job's page and press the button there."""
    page("Form"); tap("Show a job here"); wait("the strip", lambda: find("Done", own=True), 15); time.sleep(0.6)
    tap("Full name"); type_text("Asha Rao"); tap("City"); type_text("Hyderabad"); tap("Save order"); time.sleep(1.5); done()
    wait("the job's page", lambda: find("Add an item"), 15); name = state()["jobs"][0]; assert name.startswith("Practice"), name; shot("page-new-job")
    tap("Add an item"); tap("Full name", cls="EditText"); type_text("Ravi Kumar"); tap("City", cls="EditText"); type_text("Pune"); shot("page-item")
    if find_keyboard(): sh("input keyevent 4"); time.sleep(1)
    sh("input keyevent 4"); time.sleep(1); tap("Do the rest"); a = finish()
    equal(practice(), ["Asha Rao, Hyderabad, Small, plain", "Ravi Kumar, Pune, Small, plain"], f"saved orders ({a})")
    call("rows", name, "Meena Iyer, Chennai"); home(); call("icon", name)
    # Older phones hold back an app that opens right after the Home key, for about five seconds.
    wait("the job to start", lambda: state()["busy"], 15); a = finish()
    equal(practice()[-1:], ["Meena Iyer, Chennai, Small, plain"], f"saved from the icon on the home screen ({a})")

@test
def takes_a_shared_list():
    n = len(job("Orders")["rows"]); q = shlex.quote
    sh(f"am start -a android.intent.action.SEND -t text/plain -n {PKG}/.ShareActivity --es android.intent.extra.TEXT {q('Sana Khan, Delhi, Small' + chr(10) + 'Vikram Shah, Surat, Large')}")
    tap('Add to the list of "Orders"'); wait("the job's page", lambda: find("2 items added to the list."), 15)
    equal([r["Full name"] for r in job("Orders")["rows"][n:]], ["Sana Khan", "Vikram Shah"], "items added")
    sh(f"am start -a android.intent.action.SEND -t text/plain -n {PKG}/.ShareActivity --es android.intent.extra.TEXT {q('open settings')}")
    tap("Use it as an instruction"); x = wait("the instruction", lambda: next((n for w in windows() for n in w["nodes"] if n["edit"] and n["text"] == "open settings"), None), 15); assert x

@test
def approves_a_list_whose_rows_stay():
    page("List"); teach("Approve"); tap("Approve"); time.sleep(0.8); done()
    say("      steps: " + "; ".join(steps("Approve")))
    call("change", "Approve", '{"untilDone":true}'); call("run", "Approve", "2"); a = finish(240)
    equal(practice(), [str(n) for n in range(101, 126)], f"approved orders ({a})")

@test
def approves_a_list_whose_rows_leave():
    page("List,leave"); teach("Approve away"); tap("Approve"); time.sleep(1.2); done()
    call("change", "Approve away", '{"untilDone":true,"checkFirst":false}'); call("run", "Approve away", "2"); a = finish(240)
    equal(practice(), [str(n) for n in range(101, 126)], f"approved orders ({a})")

@test
def learns_from_two_showings():
    page("List"); teach("Two"); tap("Approve"); time.sleep(0.8); done(second=True); teach("Two", True)
    tap("Approve", n=0); time.sleep(0.8); tap("Done", own=True); time.sleep(2)
    say("      learned: " + state()["answer"]); page("List,leave")
    assert "next item" in state()["answer"], state()["answer"]

def tap_box(name):
    """Before Android 7, a box on a web page wants a second tap to bring up the keyboard. The strip says so."""
    tap(name)
    if SDK < 24:
        time.sleep(1)
        if find("Tap the box again", own=True, contains=True): shot("tap-again"); touch(*centre(find(name))); time.sleep(1)
def web_version(): m = re.search(r"versionName=(\d+)", sh("dumpsys package com.google.android.webview") + sh("dumpsys package com.android.webview")); return int(m.group(1)) if m else 0

@test
def repeats_on_a_web_page():
    old = SDK < 24 and web_version()
    if old and old < 60: return say(f"      left out: the web part of this test phone is version {old} from 2015. Real phones get newer ones from the Play Store")
    page("Web page"); wait("the web page", lambda: find("Add customer"), 40); teach("Web customers")
    tap_box("Customer name"); type_text("Asha Rao"); tap_box("Phone"); type_text("9848011111"); hide_keyboard()
    tap("Add customer"); time.sleep(1.5); shot("teach-web"); done()
    say("      steps: " + "; ".join(steps("Web customers")))
    call("rows", "Web customers", "Ravi Kumar, 9000000001\nMeena Iyer, 9000000002\nJohn Paul, 9000000003"); time.sleep(1)
    call("open", "Web page"); wait("the web page", lambda: find("Add customer"), 40); call("run", "Web customers", "2")
    finish()
    equal(practice(), ["Ravi Kumar, 9000000001", "Meena Iyer, 9000000002", "John Paul, 9000000003"], "saved customers")
def find_keyboard(): return any(w["type"] == 2 for w in windows())
def fill(name, text):
    """Like a person: taps the box, once more if no keyboard comes up, and types."""
    tap(name); end = time.time() + 4
    while not find_keyboard() and time.time() < end: time.sleep(0.4)
    if not find_keyboard(): say(f'      no keyboard came up, so "{name}" is tapped again'); tap(name)
    type_text(text)
def hide_keyboard():
    if find_keyboard(): sh("input keyevent 4"); time.sleep(1.6)
    if find("No", own=True): tap("No", own=True) # "Did you press Enter?"

@test
def presses_every_button_in_a_web_table():
    call("open", "Web page"); wait("the web page", lambda: find("Ship"), 40); teach("Ship"); tap("Ship"); time.sleep(1.5); done()
    call("change", "Ship", '{"untilDone":true,"checkFirst":false}'); call("run", "Ship", "2"); a = finish(200)
    equal(practice(), [f"ship {n}" for n in range(201, 213)], f"shipped orders ({a})")

CARDS = """<!doctype html><meta name=viewport content="width=device-width"><title>Parcels</title><style>body{font:17px sans-serif;margin:16px}.c{padding:14px 0;border-bottom:1px solid #ddd}button{font:inherit;padding:10px 16px}</style><h2>Parcels</h2><div id=l></div>
<script>const stay=location.search=='?stay';for(let n=501;n<=512;n++){const d=document.createElement('div');d.className='c';d.innerHTML='<div>Parcel '+n+'</div><div>'+(n%3+1)+' kg</div><button>Pack</button>';const b=d.querySelector('button');b.onclick=()=>{fetch('/done?pack%20'+n);setTimeout(()=>stay?b.replaceWith('Packed'):d.remove(),300)};l.append(d)}</script>"""

class Shop(BaseHTTPRequestHandler):
    """The practice page as a website, and a list made of plain boxes, as most websites have."""
    done = []
    def do_GET(self):
        if self.path.startswith("/cards"): body = CARDS.encode()
        elif self.path.startswith("/done?"): Shop.done.append(unquote(self.path[6:])); body = b"ok"
        else: body = open(os.path.join(os.path.dirname(__file__), "../app/src/main/assets/practice.html"), encoding="utf-8").read().replace("<script>", "<script>var app={done:function(s){fetch('/done?'+encodeURIComponent(s))}};", 1).encode()
        self.send_response(200 if self.path == "/" or self.path.startswith(("/done?", "/cards")) else 404); self.send_header("content-type", "text/html"); self.send_header("content-length", str(len(body))); self.end_headers(); self.wfile.write(body)
    def log_message(self, *a): pass

def arrived(n):
    """The website hears about the last one a moment after the page shows it, later still when the phone is busy."""
    at = time.time()
    while len(Shop.done) < n and time.time() - at < 10: time.sleep(0.1)
    if time.time() - at > 0.3: say(f"      the website heard about the last one after {time.time() - at:.1f} s")
    return Shop.done

@test
def repeats_in_chrome():
    c = "com.android.chrome"
    if f"package:{c}" not in sh("pm list packages") or SDK < 29: return say("      no up-to-date Chrome on this phone")
    s = ThreadingHTTPServer(("0.0.0.0", 8098), Shop); threading.Thread(target=s.serve_forever, daemon=True).start()
    try:
        # Without the welcome pages of a new Chrome.
        sh("echo '_ --disable-fre --no-first-run --no-default-browser-check' > /data/local/tmp/chrome-command-line; chmod 644 /data/local/tmp/chrome-command-line"); sh(f"am set-debug-app --persistent {c}")
        sh(f"pm grant {c} android.permission.POST_NOTIFICATIONS")
        def there(what):
            if find("No thanks"): tap("No thanks")
            return find(what)
        def show(path="", what="Add customer"): sh(f"am start -a android.intent.action.VIEW -d 'http://10.0.2.2:8098/{path}' -p {c}"); wait("the page in Chrome", lambda: there(what), 60); time.sleep(1)
        show(); shot("chrome"); teach("Chrome customers"); fill("Customer name", "Asha Rao"); fill("Phone", "9848011111")
        hide_keyboard()
        tap("Add customer"); time.sleep(1.5); done(); say("      steps: " + "; ".join(steps("Chrome customers")))
        call("rows", "Chrome customers", "Ravi Kumar, 9000000001\nMeena Iyer, 9000000002\nJohn Paul, 9000000003"); Shop.done.clear(); home(); took = []; at = time.time(); call("run", "Chrome customers", "2"); a = finish(120); took.append(time.time() - at)
        equal(arrived(3), ["Ravi Kumar, 9000000001", "Meena Iyer, 9000000002", "John Paul, 9000000003"], f"customers added in Chrome ({a})")
        show(); teach("Chrome ship"); tap("Ship"); time.sleep(1.5); done(); call("change", "Chrome ship", '{"untilDone":true,"checkFirst":false}'); Shop.done.clear(); at = time.time(); call("run", "Chrome ship", "2"); a = finish(200); took.append(time.time() - at)
        equal(arrived(11), [f"ship {n}" for n in range(202, 213)], f"orders shipped in Chrome ({a})")
        for path in ("cards", "cards?stay"):
            show(path, "Pack"); teach(path); tap("Pack"); time.sleep(1.2); done(); call("change", path, '{"untilDone":true,"checkFirst":false}'); Shop.done.clear(); at = time.time(); call("run", path, "2"); a = finish(120); took.append(time.time() - at)
            equal(arrived(11), [f"pack {n}" for n in range(502, 513)], f"parcels packed in Chrome, {path} ({a})")
        say("      3 customers, then 3 lists of 11 took " + ", ".join(f"{t:.0f}" for t in took) + " s")
    finally: s.shutdown(); s.server_close()

@test
def follows_simple_instructions():
    def idle(): st = state(); return not st["busy"] and st
    home(); call("say", "open settings"); wait("the Settings app", lambda: "settings" in state()["front"], 20); wait("the end of the first instruction", idle, 10)
    call("say", "go home"); wait("the home screen", lambda: "settings" not in state()["front"], 12); wait("the end of the second instruction", idle, 10)
    call("say", "make me a sandwich"); time.sleep(1); assert "AI" in state()["answer"], state()["answer"]

@test
def understands_plain_sentences():
    def got(t): return [(m[0], m[1], m[2]) for m in re.findall(r"Command\(what=(\w+), a=(.*?), b=(.*?), via=", call("parse", t, "noai"))]
    for t, want in {
        "Message Ravi: can we meet at 5": [("MESSAGE", "Ravi", "can we meet at 5")],
        "go to start, open settings, message Ravi Kumar: I will be late, sorry, check if they replied and tell me": [("APP", "settings", ""), ("MESSAGE", "Ravi Kumar", "I will be late, sorry")],
        "send a whatsapp message to Asha saying hello": [("MESSAGE", "Asha", "hello")],
        "open settings, check demo courses": [("APP", "settings", ""), ("SITE", "https://www.google.com/search?q=demo%20courses", "")],
        "open example.com": [("SITE", "example.com", "")], "open my things": [("THINGS", "", "")], "read messages from Ravi": [("READ", "Ravi", "")],
        "wait for a reply from Meena": [("WATCH", "Meena", "")], "go back": [("KEY", "back", "")], "book me a flight to Goa and pay for it": []}.items(): equal(got(t), want, t)

@test
def replies_to_a_message():
    call("open", "Chat"); tap("Let the friend write"); time.sleep(3)
    c = wait("the message", lambda: json.loads(call("chats")), 15)
    equal([(x["name"], x["reply"], x["lines"]) for x in c], [("Practice friend", True, ["Hello! Are you coming at 5?"])], "messages seen")
    try: call("reply", "Practice friend", "Yes, on my way")
    except RuntimeError:
        if SDK > 22: raise # before Android 6, the phone mixes up the answers of two broadcasts to the same app
    try: wait("the reply", practice, 12)
    except AssertionError: pass
    equal(practice(), ["reply: Yes, on my way"], "replies received")
    assert "New message from Practice friend" in call("log"), "the owner was not told"
    if SDK >= 23: assert "Practice friend" in sh("dumpsys notification --noredact"), "no notification" # older ones do not list the words

@test
def answers_for_a_busy_owner():
    call("open", "Chat"); call("set", '{"autoReply":true}'); tap("Let the friend write")
    try:
        wait("the answer", practice, 12); time.sleep(1); tap("Let the friend write"); time.sleep(4)
        equal(practice(), ["reply: I'm busy right now. I will write back soon."], "answers, only one an hour")
    finally: call("set", '{"autoReply":false}')

@test
def sends_a_text_message():
    """Goes through the phone's own Messages app. The emulator has no real network, so nothing leaves it."""
    call("person", '{"name":"Ravi Kumar","phone":"+15551234567","via":"sms"}'); home(); call("say", "Message Ravi: I will be 10 minutes late")
    x = wait("the question before sending", lambda: find("Send", own=True), 20); shot("ask-send"); touch(*centre(x)); a = finish(70, ())
    assert a.startswith("Sent to Ravi Kumar."), a
    was_sent("I will be 10 minutes late")

def was_sent(text):
    sent = "".join(sh(f"content query --uri content://sms/{box} --projection address:body") for box in ("sent", "outbox", "failed"))
    if text not in sent and "Error while accessing" in sent:
        # This phone does not let anyone read the list of messages, so look at the conversation instead.
        sh("am start -a android.intent.action.SENDTO -d sms:+15551234567"); wait("the message in the conversation", lambda: find(text, contains=True), 20); return
    assert text in sent, f"not in the phone's sent messages: {sent[:500]}"

@test
def types_a_text_that_got_lost():
    """Now and then a chat app opens the chat but loses the text on the way."""
    page("Form"); call("lost", "Ravi Kumar", "See you at the station"); time.sleep(3); wait("the end", lambda: not state()["busy"], 60); shot("typed")
    was_sent("See you at the station")

def some_app_stops(other=False):
    """Another app stops in the background, like after a real fault, and the phone says so. Newer phones say it only once in a while about the same app."""
    sh("am start -a android.settings.SETTINGS" if other and SDK >= 26 else f"am start -n app.samples/.MainActivity --es page {'crash' if SDK < 26 else 'stay'}"); time.sleep(3); page("Form")
    def stop():
        if SDK >= 26: sh(f"am crash {'com.android.settings' if other else 'app.samples'}")
        end = time.time() + 20
        while not stopped(): assert time.time() < end, "no message came up"; time.sleep(0.5)
    return stop
def stopped(): return next((w for w in windows() if w["app"] == "android" and any("stopp" in x["text"] for x in w["nodes"])), None)

@test
def ignores_a_crash_message():
    """Closing "Samples has stopped" is not part of the job that is being shown, and while a job runs, the app closes it by itself."""
    if SDK < 23: return say("      no app on this phone can be made to stop")
    sh("settings put global hide_error_dialogs 0"); sh("settings put global show_first_crash_dialog 1")
    try:
        stop = some_app_stops(); teach("Crash"); fill("Full name", "Asha Rao"); stop(); time.sleep(1.5); shot("crash")
        assert not find("Did you press Enter?", own=True), "asks about Enter"
        w, h = size(); b = find("Close app") or find("OK"); say(f"      closed with {b['name'] if b else 'a tap beside it'}"); touch(*(centre(b) if b else (w // 2, int(h * 0.93)))); time.sleep(1.5)
        assert not stopped(), "the message is still there"
        fill("City", "Pune"); hide_keyboard(); tap("Save order"); done(); got = steps("Crash"); say("      steps: " + "; ".join(got))
        assert not any("app" in s or " OK " in s or s.startswith("TAP  [") for s in got) and any("City" in s for s in got) and any("Save order" in s for s in got), got
        call("rows", "Crash", "Ravi Kumar, Chennai"); stop = some_app_stops(True); stop(); shot("crash-again"); call("run", "Crash", "2"); a = finish()
        if SDK >= 24: assert not stopped(), "the app left the message there" # before that, it can press the buttons under it
        equal(practice()[-1:], ["Ravi Kumar, Chennai, Small, plain"], f"orders ({a})")
    finally: sh("settings put global hide_error_dialogs 1")

@test
def waits_for_messages_that_pop_up():
    """A message of a chat app that pops up over the list must not get the taps meant for the list."""
    if SDK < 24: return say("      before Android 7 the app always presses the buttons without a finger, so nothing can get in the way")
    if SDK >= 33: sh("pm grant app.samples android.permission.POST_NOTIFICATIONS")
    pop = lambda more="": sh("am broadcast -f 0x10000000 -n app.samples/.Pop" + more)
    # From Android 15 on, a phone shows no messages in the first two minutes after it was started.
    if SDK >= 35: time.sleep(max(0, 220 - float(sh("cat /proc/uptime").split()[0])))
    # Finished rows leave this list, so the next one is always right under the message.
    sample("recycler,leave", "Pack"); teach("Busy"); tap("Pack"); time.sleep(1.2); done(); call("change", "Busy", '{"untilDone":true,"checkFirst":false}')
    over = threading.Event(); count = [1]
    def chatter():
        while not over.wait(9): pop(); count[0] += 1
    # Usually the app presses buttons without a finger. A real tap goes to whatever lies on top.
    call("set", '{"fingerTaps":true}'); pop(); time.sleep(1); t = threading.Thread(target=chatter, daemon=True); t.start()
    try: call("run", "Busy", "2"); time.sleep(2.5); shot("pop-up"); a = finish(280)
    finally: over.set(); t.join(); call("set", '{"fingerTaps":false}'); pop(" --ez off true"); time.sleep(1.5)
    log = call("log"); waited = log.count("no longer covered"); say(f"      {count[0]} messages popped up, waited {waited} times, tapped again {log.count('took my tap')} times"); assert waited, "none of them was in the way"
    equal(sampled(), [f"pack {n}" for n in range(301, 331)], f"done in the sample app ({a})")

@test
def stops_at_once():
    page("List")
    if "Approve" not in state()["jobs"]: teach("Approve"); tap("Approve"); time.sleep(0.8); done(); page("List")
    call("change", "Approve", '{"untilDone":true,"checkFirst":false,"done":1}'); call("run", "Approve", "1"); time.sleep(4)
    tap("Stop", own=True); time.sleep(2.5); n = len(practice()); assert not state()["busy"], "still busy"; time.sleep(3); assert len(practice()) == n, "went on after Stop"

@test
def waits_while_you_touch():
    """A touch of the owner makes the job wait for a moment. The job's own presses do not."""
    page("List"); call("change", "Approve", '{"untilDone":true,"checkFirst":false,"done":1}'); call("run", "Approve", "1"); wait("the job to run", lambda: len(practice()) > 2, 20)
    w, h = size(); touch(w - 20, h // 2); wait("the pause", lambda: state()["status"].startswith("Waiting while"), 3, 0.1)
    n = len(practice()); wait("the job to go on", lambda: len(practice()) > n + 2, 15); tap("Stop", own=True); time.sleep(1.5); assert not state()["busy"], "still busy"

# ---- an app built like everyday apps: RecyclerView and Compose ----

def sample(p, wanted):
    sh(f"am start -n app.samples/.MainActivity --es page {shlex.quote(p)}"); wait("the sample app", lambda: find(wanted), 30); time.sleep(0.5)
def sampled():
    lines = [l.split("SAMPLE", 1)[1].split(":", 1)[1].strip() for l in sh("logcat -d -s SAMPLE:I").splitlines() if "SAMPLE" in l and ": " in l]
    start = max([i for i, l in enumerate(lines) if l.startswith("open ")], default=-1); return lines[start + 1:]
def sample_list(name, p, button, verb, numbers, leave):
    if SDK < 23: return
    sample(p + (",leave" if leave else ""), button); teach(name); tap(button); time.sleep(1.2); done()
    if not leave: say("      steps: " + "; ".join(steps(name)))
    call("change", name, '{"untilDone":true,"checkFirst":false}'); call("spy", "on"); call("run", name, "2"); a = finish(260); heard = call("spy").split("\n")
    equal(sampled(), [f"{verb} {n}" for n in numbers], f"done in the sample app ({a})")
    assert any(" app.samples " in l for l in heard), "heard nothing of what the sample app did"
    at = sample_times()[2:]; each = sorted(b - a for a, b in zip(at, at[1:]))[len(at) // 2]; say(f"      {each:.1f} s for each item")
    if each > 1.6:
        # What kept it waiting? Show what the phone reported between two items.
        a, b = at[8:10]; clock = lambda l: sum(float(x) * k for x, k in zip(l[:12].split(":"), (3600, 60, 1)))
        say("      reported in between: " + " / ".join(l[6:] for l in heard if l[2:3] == ":" and a - 0.05 <= clock(l) <= b + 0.05)[:1800])
def sample_times():
    """When each item was done, in seconds of the day, since the sample app was opened last."""
    lines = [(l.split()[1], l.split(": ", 1)[1].strip()) for l in sh("logcat -d -v threadtime -s SAMPLE:I").splitlines() if "SAMPLE" in l and ": " in l]
    start = max([i for i, (_, t) in enumerate(lines) if t.startswith("open ")], default=-1)
    return [sum(float(x) * k for x, k in zip(t.split(":"), (3600, 60, 1))) for t, _ in lines[start + 1:]]

@test
def modern_list_rows_stay(): sample_list("Pack", "recycler", "Pack", "pack", range(301, 331), False)
@test
def modern_list_rows_leave(): sample_list("Pack away", "recycler", "Pack", "pack", range(301, 331), True)
@test
def compose_list_rows_stay(): sample_list("Send", "list", "Send out", "send", range(401, 431), False)
@test
def compose_list_rows_leave(): sample_list("Send away", "list", "Send out", "send", range(401, 431), True)
@test
def compose_form():
    if SDK < 23: return
    sample("form", "Save customer"); teach("Compose form"); tap("Full name"); type_text("Asha Rao"); tap("City"); type_text("Hyderabad")
    hide_keyboard()
    tap("Save customer"); time.sleep(1.2); done(); say("      steps: " + "; ".join(steps("Compose form")))
    call("rows", "Compose form", "Ravi Kumar, Pune\nMeena Iyer, Chennai\nJohn Paul, Kochi"); sample("form", "Save customer"); call("run", "Compose form", "2"); finish()
    equal(sampled(), ["save Ravi Kumar, Pune", "save Meena Iyer, Chennai", "save John Paul, Kochi"], "saved in the sample app")

@test
def again_and_again():
    """Only with the part "again": shows the same job over and over, to catch what goes wrong once in a while."""
    if only != ["again"]: return
    end = time.time() + 960; i = bad = 0
    while time.time() < end:
        i += 1; adb("logcat", "-c")
        try:
            sample("form", "Save customer"); teach(f"Again {i}"); tap("Full name"); type_text("Asha Rao"); tap("City"); type_text("Hyderabad"); hide_keyboard()
            tap("Save customer"); time.sleep(1.2 if i % 2 else 0.4); done(); got = steps(f"Again {i}"); assert sum("Save customer" in s for s in got) == 1, got; equal(sampled(), ["save Asha Rao, Hyderabad"])
        except Exception as e:
            bad += 1; say(f"      {i}: {type(e).__name__} {e}"); shot(f"again-{i}"); open(f"{OUT}/again-{i}.txt", "w", encoding="utf-8").write(adb("logcat", "-d", timeout=60))
            for b in ("No", "Cancel"):
                if find(b, own=True): tap(b, own=True)
    say(f"      shown {i} times, {bad} went wrong"); assert not bad

class Fake(BaseHTTPRequestHandler):
    """A stand-in for the AI service."""
    turns = []; seen = []
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["content-length"]))); Fake.seen.append((dict(self.headers), body))
        r = Fake.turns.pop(0)(body); data = json.dumps(r).encode()
        self.send_response(200); self.send_header("content-type", "application/json"); self.send_header("content-length", str(len(data))); self.end_headers(); self.wfile.write(data)
    def log_message(self, *a): pass
def use(name, **i): return {"type": "tool_use", "id": f"toolu_{len(Fake.seen)}", "name": name, "input": i}
def turn(*blocks): return {"id": "msg_1", "type": "message", "role": "assistant", "model": "claude-opus-5-6", "content": [{"type": "thinking", "thinking": "", "signature": "abc"}, *blocks], "stop_reason": "tool_use" if any(b["type"] == "tool_use" for b in blocks) else "end_turn", "usage": {}}
def number(body, words):
    for r in reversed(body["messages"][-1]["content"]):
        m = re.search(r"\[(\d+)\] [^\n]*" + re.escape(words), r["content"] if isinstance(r["content"], str) else "")
        if m: return int(m.group(1))
    raise AssertionError(f"{words} was not listed: {json.dumps(body['messages'][-1])[:900]}")

@test
def carries_out_what_the_ai_decides():
    s = ThreadingHTTPServer(("0.0.0.0", 8099), Fake); threading.Thread(target=s.serve_forever, daemon=True).start()
    try:
        page("Form"); call("server", "http://10.0.2.2:8099"); Fake.seen.clear()
        Fake.turns = [lambda b: turn(use("look")), lambda b: turn(use("type", item=number(b, "Full name"), text="Sana Khan")), lambda b: turn(use("type", item=number_any(b, "City"), text="Delhi")),
            lambda b: turn(use("tap", item=number_any(b, "Save order"))), lambda b: turn(use("press", key="Reboot")), lambda b: turn({"type": "text", "text": "The order is saved."})]
        call("say", "fill in the practice form for Sana Khan in Delhi and save it"); a = finish(90, ("Yes, do it",))
        equal(a, "The order is saved.", "answer"); equal(practice(), ["Sana Khan, Delhi, Small, plain"], "saved orders")
        h, b = Fake.seen[-1]; h = {k.lower(): v for k, v in h.items()}
        assert h["anthropic-version"] == "2023-06-01" and h["anthropic-beta"] == "server-side-fallback-2026-07-01" and b["fallbacks"] == "default", "request headers"
        for (_, x), (_, y) in zip(Fake.seen, Fake.seen[1:]): assert y["messages"][:len(x["messages"])] == x["messages"], "earlier messages were changed"
        last = b["messages"][-1]["content"][0]; assert last["is_error"], "a wrong key was not reported as an error"
    finally: call("server", "https://api.anthropic.com"); s.shutdown()
@test
def reaches_the_ai_service():
    """Only as far as the door: with a made-up key the real service has to answer that the key is wrong. It shows that this Android version can still talk to it securely."""
    call("key", "sk-ant-made-up"); page("Form"); call("say", "fill in the practice form")
    try: equal(finish(120, ()), "The AI key was not accepted. Check it under More.", "answer")
    finally: call("key", "")
def number_any(body, words):
    for m in reversed(body["messages"]):
        if m["role"] == "user" and isinstance(m["content"], list):
            try: return number({"messages": [m]}, words)
            except AssertionError: pass
    raise AssertionError(f"{words} was never listed")

@test
def shows_its_pages():
    call("open", "Main"); time.sleep(2); tap("Do"); shot("page-do")
    for t in ("Teach", "Replies", "More"): tap(t, contains=False); time.sleep(0.8); shot(f"page-{t.lower()}")
    tap("Teach")
    if "Orders" in state()["jobs"]:
        for _ in range(6):
            if find("Orders"): break
            swipe_up()
        tap("Orders"); shot("page-job")
    if SDK >= 29: sh("cmd uimode night yes"); time.sleep(2); shot("page-job-dark"); sh("input keyevent 4"); time.sleep(1); tap("Do"); shot("page-do-dark"); sh("cmd uimode night no")

@test
def is_set_up_over_the_cable():
    """What the PC app does on its page "My phone", here on a phone that never had this app."""
    adb("uninstall", PKG); time.sleep(1); out = adb("install", "-r", APK, timeout=240); assert "Success" in out, out
    def add(setting, service):
        now = sh(f"settings get secure {setting}").strip(); now = "" if now == "null" else now
        if service not in now.split(":"): sh(f"settings put secure {setting} '{now + ':' + service if now else service}'")
    def switch_on():
        if SDK >= 33: sh(f"pm grant {PKG} android.permission.POST_NOTIFICATIONS")
        add("enabled_accessibility_services", f"{PKG}/{PKG}.AgentService"); sh("settings put secure accessibility_enabled 1")
        if SDK >= 27: sh(f"cmd notification allow_listener {PKG}/{PKG}.Listener")
        else: add("enabled_notification_listeners", f"{PKG}/{PKG}.Listener")
    switch_on(); sh(f"am start -n {PKG}/.MainActivity"); good = 0
    # The phone may still be clearing up after the uninstall, and forget the permissions again.
    for i in range(12):
        time.sleep(1); good = good + 1 if all(PKG in sh(f"settings get secure {s}") for s in ("enabled_accessibility_services", "enabled_notification_listeners")) else 0
        if good == 3: break
        if not good: say("      the phone forgot the permissions, so they are switched on again"); switch_on()
    wait("both permissions", lambda: state()["service"] and state()["listener"], 30)
    wait("the first page", lambda: find("What should I do?"), 10); assert not find("Let me see and tap"), "the first page still asks for the permission"; shot("after-cable")

@test
def the_published_app_starts():
    """The very file that people download has no door for these tests, so this one looks at it from outside."""
    adb("uninstall", PKG); time.sleep(1); out = adb("install", "-r", APK.replace("check/app-check", "release/app-release"), timeout=240); assert "Success" in out, out
    adb("logcat", "-c"); sh(f"am start -n {PKG}/.MainActivity")
    def inside(what, words): return re.search(words, sh(f"dumpsys {what}")) and True
    def running():
        sh(f"settings put secure enabled_accessibility_services {PKG}/{PKG}.AgentService"); sh("settings put secure accessibility_enabled 1")
        return inside("accessibility", r"Service\[label=Phone Agent")
    wait("its first page", lambda: inside("activity activities", r"(Resumed|Focused)Activity\W.*" + re.escape(PKG) + r"/\.MainActivity"), 40)
    wait("its service", running, 40, 2); time.sleep(4); shot("published")
    bad = [l for l in adb("logcat", "-d", timeout=60).split("\n") if re.search(r"AndroidRuntime|VerifyError", l)]
    assert not any("FATAL" in l or "VerifyError" in l for l in bad), "\n".join(bad[:12])

# ---- getting the phone ready ----

def ready():
    wait("the phone", lambda: sh("getprop sys.boot_completed").strip() == "1", 120)
    say(adb("install", "-r", *(["-g"] if SDK >= 23 else []), APK, timeout=180).strip().split("\n")[-1])
    if SDK >= 23: say(adb("install", "-r", APK.replace("app-check", "samples-release").replace("check/", "samples/"), timeout=180).strip().split("\n")[-1])
    sh("settings put global hide_error_dialogs 1") # a busy test computer makes the home screen "not respond" now and then
    for k in ("window_animation_scale", "transition_animation_scale"): sh(f"settings put global {k} 0.5")
    sh("settings put secure show_ime_with_hard_keyboard 1"); sh("input keyevent 82"); sh("wm dismiss-keyguard"); sh("svc power stayon true")
    sh(f"settings put secure enabled_notification_listeners {PKG}/{PKG}.Listener"); sh(f"cmd notification allow_listener {PKG}/{PKG}.Listener")
    sh(f"settings put secure enabled_accessibility_services {PKG}/{PKG}.AgentService"); sh("settings put secure accessibility_enabled 1")
    call("state")
    for i in range(6):
        try: wait("the accessibility service", lambda: state()["service"], 15); break
        except AssertionError:
            if i == 5: raise
            # A phone that has only just started may forget it.
            sh("settings put secure enabled_accessibility_services none"); time.sleep(1); sh(f"settings put secure enabled_accessibility_services {PKG}/{PKG}.AgentService"); sh("settings put secure accessibility_enabled 1")
    if SDK >= 30: sees_other_apps()
    say(f"Android {sh('getprop ro.build.version.release').strip()} (API {SDK}), {json.dumps(state())}")

def sees_other_apps():
    """Android 13 can lose track of which apps this one may see when it is installed within seconds of the phone's very first start."""
    def unseen(): return set(re.findall(r"^\s*([\w.]+)/[\w.$]+\s*$", sh("cmd package query-activities --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER"), re.M)) - set(call("apps").split())
    for i in range(4):
        gone = sorted(unseen())
        if not gone: return
        say(f"      cannot see {len(gone)} apps, such as {gone[:3]}")
        if i == 3: return
        time.sleep(12)
        if i: adb("install", "-r", "-g", APK, timeout=180); wait("the accessibility service", lambda: state()["service"], 40)

def closed_by_the_phone(since):
    """A phone that has just started may end an app in use, such as Chrome when Google's own services start again."""
    return re.search(r"Killing \d+:(com\.android\.chrome|app\.samples)\S* \(adj 0\): depends on .{0,90}", sh(f"logcat -d -T '{since}' ActivityManager:I '*:S'"))

def main():
    failed = 0
    try: ready()
    except Exception: say("FAIL getting ready\n      " + traceback.format_exc()[-1200:].replace("\n", "\n      ")); adb("logcat", "-d", "-t", "400"); open(f"{OUT}/logcat.txt", "w", encoding="utf-8").write(adb("logcat", "-d", timeout=60)); return 1
    for t in tests:
        name = t.__name__.replace("_", " ")
        if only and not any(o in t.__name__ for o in only): continue
        for again in (True, False):
            start = time.time(); since = sh("date '+%m-%d %H:%M:%S.000'").strip()
            try: t(); say(f"PASS {name} ({time.time() - start:.0f} s)"); break
            except Exception as e:
                gone = again and closed_by_the_phone(since)
                if not gone: failed += 1
                say(f"{'STOPPED' if gone else 'FAIL'} {name} ({time.time() - start:.0f} s)\n      {type(e).__name__}: {str(e)[:1500]}")
                try: shot("fail-" + t.__name__[:24]); say("      log: " + " / ".join(call("log").split("\n")[:6]))
                except Exception as x: say(f"      {x}")
                try:
                    for b in ("Stop", "Cancel"):
                        if find(b, own=True): tap(b, own=True)
                except Exception: pass
                if not gone: break
                say(f"      once more, because the phone itself closed the app: {gone[0]}"); time.sleep(10)
    open(f"{OUT}/logcat.txt", "w", encoding="utf-8").write(adb("logcat", "-d", timeout=60))
    say(f"{failed} FAILED" if failed else "ALL PASSED"); return 1 if failed else 0

sys.exit(main())
