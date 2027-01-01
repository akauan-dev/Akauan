AKAUAN 1.5.158 · lightweight browser
===================================

(Em português: LEIA-ME.txt)

INSTALLED FROM THE MICROSOFT STORE?
Some parts of this manual are for the version you extract (zip). In the Store
version:
- Installing and updating: the Store does both. Ignore "INSTALL" and replacing
  the files in the folder.
- Your data is in the package folder, under %LOCALAPPDATA%\Packages (the full
  path is in menu (⋯) > About Akauan), not in %LOCALAPPDATA%\Pluma. The
  erros.log file is there too. Data from the zip version does not move to the
  Store version by itself.
- Quick start: turn it on in Windows Settings > Apps > Startup (Akauan's
  Settings have a link there).
- Default browser: Settings > General > "Make Akauan the default browser" opens
  the right Windows page.
- Uninstall: Windows Settings > Apps > Installed apps > Akauan > Uninstall. The
  data folder is removed with it.
- The test version ("canal-teste") does not exist in the Store.

NEW IN 1.5.158: GOOGLE SPONSORED RESULTS
- Sponsored results in Google Search (top, bottom, side and product carousels) are now
  hidden. The block lists already had these rules, but they are written for
  "www.google.*", and Akauan only understood "google.*".
- The same fix applies to other sites with rules of this kind.

NEW IN 1.5.157
- First tab of another account: the page waits for the list of blocked sites instead
  of opening with only the short starter list.
- The malicious site list is never read twice at the same time.
- Very fast pages, or pages that fail to open: title, notices and the startup log
  are right even when they finish before the window shows up.

NEW IN 1.5.156: FIRST PAGE PROTECTED FROM THE START
Fixes for flaws created by the rush for speed in test versions 1.5.145 to 1.5.155,
and for an older one (malicious sites):
- The block list rules for site scripts (+js) work on the first page again. In the
  test versions they only worked from the second page on.
- The first page is requested only after the engine confirms Akauan's script, with
  the certificate, permission, pop-up and inner frame handlers already in place.
- The malicious site list now checks the first page too. It is kept ready in a file
  (listas\malware.bin) that opens in a few thousandths of a second.
- Links opened while the window is still being built are no longer lost.
- After an engine update, the first page waits for the full lists (2 s at most)
  instead of opening with only the short starter list.
- The rules that hide ads are read as soon as the page is requested, not after it
  finishes.

NEW FROM 1.5.145 TO 1.5.155: STARTUP
- The page is requested before the window shows up. The engine gets Akauan's answer
  before the tab hooks up what is only needed later (title, icon, menu).
- The window code is compiled by .NET on up to three cores at once, and fonts are
  prepared separately: the window shows up much earlier.
- Settings, tabs and favorites are read by a small reader of our own. The .NET one
  loaded large libraries Akauan does not use. Anything the new reader does not
  accept goes to the old one, so no file stops opening.
- Extensions start after the first page has been drawn. Its blocking is already
  inside the engine from the start.
- The .NET notes feature added in 1.5.142 is gone: it used more CPU without opening
  any faster.

NEW FROM 1.5.141 TO 1.5.144: STARTUP
- Only the essentials run before the engine starts; settings are read on another
  core at the same time (141).
- Akauan's code is compiled by .NET on another core while the engine starts.
  Measured: the window waits half as long, and total CPU at startup rises by about
  5% (142).
- Quick start: the click calls the waiting Akauan directly, the page is requested
  before the window appears, and the first launch of the day finds everything
  ready (143).
- Two links opened almost together on the first launch of the day: the second one
  was lost. Now both open, with the last one in front (144).

NEW IN 1.5.140: STARTUP
- The engine is now the first thing Akauan starts, before settings, lists and the
  window. Until now it only started once the window was built. It is the slowest
  part, and it now runs alongside everything else.
- Lists and the page script are prepared in parallel while the engine starts. The
  page is requested as soon as the engine answers; extensions and the rules check
  wait for it to arrive.
- abertura.log shows more stages, accurate to 1 ms (before: 16 ms).

NEW IN 1.5.139
- New logo (138).
- Protected site: the padlock stays a padlock, only its color changes. It used to
  become a shield and looked like the ad blocking button (139).

NEW IN 1.5.137: LIGHTNESS (one version per gain, from 1.5.130 to 1.5.137)
Measured on 15 real pages, against 1.5.67: Akauan uses a quarter of the CPU it
used on each page. A page with several frames from other sites starts about 40%
sooner.
- Link prefetching: only the link where the mouse stopped is looked at. The engine
  used to check every link on the page at each change, which was heavy on endless
  scrolling pages (130). Site that refuses it: one attempt per page (137).
- Page being built: handled in batches, not element by element (131).
- Search for ad-blocker notices: no longer turns on JavaScript in frames that do
  not use it (132).
- "+js" list rules: a quarter of the size in each page and frame (133).
- Ordinary tabs have no request filter at all (134), and inner frames do not send
  Akauan what it does not use (135).
- Hiding rules: half the memory and faster reading on startup (136).

NEW IN 1.5.129: SECURITY (one version per fix, from 1.5.74 to 1.5.129)
- An extension package can no longer replace the verified manifest with another
  one hidden inside it: that way, an innocent-looking extension got access to
  everything and the identity of Akauan's bridge (116).
- Extension network rules: only valid if the permission was requested (117);
  declaring "com.br" or only http does not give it other people's sites (118); a
  file outside its folder is not read (119). A site pattern with no name does not
  match every site (120).
- An extension update that starts asking for subdomains, the page where you click
  or content blocking waits for your yes (121).
- A site can no longer fake clicks, warnings or card fields using a blank frame
  (122). An address that merely starts with "127." gets every warning (123).
- Pasted-command scam: the page can no longer fool the check with "cut", swapped
  functions or a text that changes on the way (124).
- The PDF editor opens in a separate profile, out of reach of extensions (125).
- Clearing history and cookies also reaches the other accounts, even with no tab
  open (126).
- Fixes: extensions can download files from the internet again (127); the padlock
  menu applies to the site on screen (128); barrier with nested sites, scripts
  that declare "var chrome" and imported bookmarks (129).
- Extensions: scripts running inside websites can no longer give orders to Akauan
  in the extension's name (74). An update that asks for more access waits for your
  approval (75). Extension pages cannot open files on your computer (82).
- A window opened by a website does not show the address before it responds: a
  scam could show a bank's address over a fake screen (76).
- Invalid certificate accepted with "continue anyway": "Not secure" instead of the
  padlock (77).
- A copied password does not go to Windows clipboard history (Win+V) or to the
  cloud (78).
- The private window leaves no website names in the error log. "Clear all history"
  also clears the engine's. New: "Clear cookies and cache" (79).
- PDF editor: programs inside the PDF do not run, and it has no internet access
  (80).
- Windows DLLs are loaded only from the system folder (81). Pages cannot read the
  code of the messages sent by Akauan's script (83).
- "Protected site" means the site on screen. A fake page could request a bank's
  address, cancel halfway and keep the bank's shield, with scam warnings off (84).
- Link cleaning: the page that has the link opens the clean address. Opened by
  Akauan, it reached the other site as if you had typed it, and a malicious site
  could use that to act on your account (85).
- An extension can only use what it declared when installed: signing in for you,
  downloads, notices, search, menus and side panel are now checked by Akauan
  too (86).
- "Not secure" because of a certificate goes away once the certificate is good
  again (a hotel Wi-Fi sign-in page, for example) (87).
- Lookalike address warning: also covers pages inside free hosting services
  ("itau-seguro.wixsite.com"), where many scams live (88).
- Deleted history and passwords are really gone from the disk. The text used to
  stay inside the file until something else was written over it (89).
- An extension that acts "only on the page where you click" can no longer reach
  other sites: it used to be able to read any of them with your login and its
  cookies, with no click at all (90). The network part is blocked by rules in the
  engine itself (100); scripts and cookies, by Akauan. Limit: this holds an
  ordinary extension. One made on purpose to fool Akauan may still get through,
  and the install screen warns you: only install from people you trust. The barrier also covers
  what the extension sends without reading, such as images and forms (104), checks
  who the server released the answer to (105) and closes together with the
  extension's popup (106). The click does not count for frames of other sites
  inside the page (107), and the extension's own network rules neither bring the
  barrier down nor stop working because of it (108), nor turn it off some other way
  (109). The barrier respects http or https, subdomain and port (114 and 115).
- The same extension cannot redirect pages or change the protections of sites it
  did not declare: one of its rules could swap your bank's address for another
  (110). Its user scripts stay on the declared sites (111). If the tab moves to
  another site right after the click, its code does not enter the new site (113).
- Requests for more access made by these extensions now reach you: they used to
  think they already had everything (112).
- Card filling: refused if the page reaches Akauan's internal channel (91).
- The list of passwords to delete is protected by your Windows account, and the
  password and history files are rebuilt after a deletion (92).
- "Captcha" scam that makes you paste a command: also blocked when the page tries
  to copy it through a blank window (93), windows inside windows or a hidden frame
  (102).
- Lookalike address warning: also covers sub-addresses in hosting services
  ("login.itau.s3.amazonaws.com") (94).
- Fixes: local IPv6 address with a port no longer shows as "Not secure" (95);
  extensions can download files they build themselves (96); less memory while the
  window is closed (97); list rules that exclude part of a site are respected
  (98); memory limit in the PDF editor (99); access to a declared site covers the
  whole site, as in Chrome (101); rule count in the diagnostics (103).
- User scripts: install only the ones you trust. They run in the same space as the
  extension that manages them and can reach what it stores (the engine does not
  offer Chrome's separate space).

NEW IN 1.5.73: CHROME EXTENSIONS WORK BETTER
- Extensions can now open, close and switch tabs, open windows, show a counter on
  their icon, add items to the right-click menu, use the side panel, show notices
  and have their own keyboard shortcuts. The engine does not provide these
  features: Akauan does.
- User scripts (Tampermonkey, ScriptCat and the like) now work. Akauan registers
  each script with the engine, and it runs on pages at no extra cost.
- Extensions that act "only on the page where you click" now work.
- Before installing, Akauan shows what the extension will be able to do.
- The extension's window takes the size of its content.
- Extensions already installed are adjusted automatically, keeping their data.
- Extensions… > "Test compatibility": checks the features one by one and builds a
  report (in Portuguese).
- With no extension installed, none of this runs.

NEW IN 1.5.67
- Malicious sites (URLhaus and NoCoin lists) are now blocked when you open them
  too: a clicked link, a typed address or a redirect. A notice appears with
  "Open anyway". Before, the list only applied when the address was embedded in
  another page.
- Address bar: "report.pdf", "node.js" and other names whose ending is not a
  real domain become a search, instead of an error page.
- "Suspicious address" no longer flags legitimate sites in other alphabets
  (Russian, Greek, Chinese, Arabic...) or with Polish, Czech or Turkish letters.
  It flags mixed alphabets and letters that imitate ours.
- Sites with accents typed in Settings (protected, no blocking...) now work.
- Security: pages can no longer reach Akauan's script (before, a site could
  turn off the word filter and hidden elements, or send a made-up Pix code to
  the payment check). The PDF editor only answers the editor tab.
- Pix check: reads the right code even when a number with "000201" appears
  before it, and ignores hidden fields.
- Cards, passwords, bookmarks and settings are saved in a way that never leaves
  a file half-written or missing.
- Extensions: only the current package format (CRX3).
- PDF editor: a PDF taken from a site can be up to 50 MB (larger: save it and
  use "Edit a PDF from the computer…").

NEW IN 1.5.66: AKAUAN IS NOW ALSO IN ENGLISH
- Akauan opens in the Windows language: Portuguese on Windows in Portuguese;
  English in any other language.
- To choose: Settings > General > Language (Automatic, Português or English).
  It takes effect when Akauan reopens; it offers to reopen right away, with the
  tabs as they are.
- In English, Google Translate translates pages into English, and search
  suggestions and the engine's own menus also come in English.
- The Pix, boleto and new-store warnings keep working in any language (Pix and
  boleto are Brazilian payment methods).

THE NAME CHANGED: Pluma is now called Akauan (from Tupi, an Indigenous language
of Brazil: the acauã is the laughing falcon; one reading of the name is "swift,
fast"). It is the same browser.

Coming from Pluma: replace the files in the folder with the new ones, as in an
update.
- Your data stays where it was (%LOCALAPPDATA%\Pluma): tabs, bookmarks,
  passwords, cards and settings, with no migration.
- The program is now Akauan.exe. On the first start it deletes the old
  Pluma.exe left in the folder. If you had Pluma pinned to the taskbar or Start,
  that shortcut stops working: unpin it and pin Akauan.
- If Pluma was the default browser, it still is: the Windows registration is
  updated by itself and shows up as "Akauan".

INSTALL (zip version)
1. Before extracting: right-click Akauan.zip > Properties > check "Unblock" >
   OK. (This avoids Windows warnings about files from the internet.)
2. Extract the Akauan folder to a permanent place, for example
   C:\Users\<you>\Akauan.
3. Open Akauan.exe. If Windows shows "Windows protected your PC", click
   "More info" > "Run anyway" (the program has no paid digital signature, hence
   the warning).
4. To pin it to the taskbar: with Akauan open, right-click its icon > "Pin to
   taskbar".

Nothing else needs to be installed: Akauan uses .NET Framework 4.8 and WebView2,
which already come with Windows 11. On the first start, the block lists are
downloaded in the background (about 15 seconds after it opens).

Updating from an earlier version: replace the files in the folder with the new
ones. Settings, tabs and passwords are kept.

IMPORT FROM EDGE (OR CHROME, BRAVE, FIREFOX)
On the first start Akauan offers to import. Later: menu (⋯) > "Import data from
another browser…". You get bookmarks (with folders), history, site icons and the
default search engine. Close the other browser first, because it locks its own
files while it is open.
Passwords and logins can't be imported: sign in once on each site and accept
saving the password.

LANGUAGE (IDIOMA)
Settings > General > Language: Automatic (the Windows language), Português or
English. It takes effect when Akauan reopens.
Configurações > Geral > Idioma: Automático (o idioma do Windows), Português ou
English. Vale ao reabrir o Akauan.

SECURITY
- The padlock to the left of the address means a secure connection.
  "Not secure" (red) = a connection without encryption: don't type passwords.
  "Suspicious address" = the domain mixes alphabets or uses letters from another
  alphabet that imitate ours (a common trick on fake bank sites).
- Click the padlock to see the site's status and turn things on or off:
  protected site, ad blocking and pop-ups.
- Protected sites (banks, government and other sensitive systems, editable in
  Settings > Security): Akauan doesn't interfere at all on these pages. The
  default list has Brazilian banks and government sites; add your own bank.
- Pop-ups opened without your click are blocked; a red icon in the bar lets you
  open them anyway or allow the site.
- When a site goes full screen, a notice with its address appears. If a full
  screen shows an address bar without that notice, be suspicious: it is drawn
  by the site. Esc exits full screen.
- Cryptocurrency miners (scripts that push the CPU to 100% to mine coins for the
  site owner) are blocked, along with the malicious sites list: inside pages
  and also when you open the address (a notice appears, with "Open anyway").
- Text starting with "javascript:" or "data:" pasted into the address bar is
  not opened (a common scam: "paste this into the bar"). It becomes a search.
- Fake "captcha" that tells you to press Win+R and paste (a scam that installs
  malware through PowerShell): no site can put a Windows command on your
  clipboard. A notice appears, with "Copy anyway" for when it is on purpose (a
  tutorial, for example).
- Known advertising pop-ups (pop-up rules from the lists) don't open, even with
  a click.
- Blocking also uses the address rules from the lists ("only the videos in the
  /library/ folder of such server", "the /zoneload/ address of the site
  itself"), besides whole domains. That is how ads delivered by the site itself,
  or by a server that also delivers the content, are stopped. An ad video becomes
  an empty 1-second video, and the player moves on to the real video. The page
  diagnostics show which rule stopped each thing.

DEFAULT BROWSER
Settings > General > "Make Akauan the default browser". Akauan joins the Windows
list of browsers and opens the "Default apps" screen, where you choose Akauan
under "Web browser" (in Windows 11, "Set default" at the top of the page).
Windows doesn't let any program make that change by itself.
After that, links from email, WhatsApp and documents open in Akauan, and .html
files can be opened with it ("Open with").
If you move the Akauan folder, the registration fixes itself on the next start.

WHEN AKAUAN OPENS
Settings > General > "When Akauan opens": continue where I left off (default;
tabs only load when you click them), blank page (the lightest start) or a
specific page.

BOOKMARKS ON THE BAR
- Width: Settings > General > "Width of bookmarks on the bar" (normal, medium,
  narrow or icon only; the name shows when you hover).
- Drag a bookmark from the bar onto the "›" button and wait half a second: the
  list of hidden ones opens and you drop it wherever you want. It also works the
  other way: drag from the list to the bar.

DRAG IMAGES AND FILES TO ANOTHER TAB (e.g. WhatsApp Web)
Drag the image (from a page or from the computer) onto the WhatsApp tab and wait
half a second over it: the tab opens. Drop it in the chat, and the image is ready
to send, as in Edge.

QUICK START (optional)
(In the Store version, opening with Windows is turned on in Windows Settings >
Apps > Startup.)
Settings > Performance > "Quick start": Akauan opens hidden when Windows starts
and keeps the engine ready. Clicking the icon shows the window almost instantly
(about 0.3 s, against 0.8 to 1 s without it), even right after turning on the
computer.
Closing the window doesn't quit Akauan either: it hides, closes the engine and
opens a new, clean one, and the next opening is as fast as the first. Tabs,
session cookies and logins that last "until the browser closes" (bank ones, for
example) are gone, as in a real close. Cost: about 100 to 150 MB of memory while
it waits, and almost no CPU. To quit for real: menu (⋯) > Quit Akauan (the item
only appears with quick start on). Engine options changed in Settings take
effect on the next close.
A new version in another folder (or updated by the store) while the old one
waits hidden: the old one exits and the new one takes over. To replace the files
in the same folder, first use "Quit Akauan" (Windows doesn't let you replace a
program that is running).
Only one Akauan: opening it again while it is open (or clicking a link in
another program) brings up the window that is already open, with the link in a
new tab.

BACKGROUND TASKS WITHOUT PEAKS
Updating the block lists, reading the history, checking extensions and passwords
and building the engine rules run in a single queue, one task at a time, with
the lowest Windows priority (processor, disk and memory). Each one waits for you
to stop using the computer (or for Akauan to be minimized or hidden) with the
processor free, and works at a slow pace: at most about 25% of one core, with no
peak on the graph. The lists are only downloaded if they changed (Akauan asks the
server first); with no change, nothing is parsed again. Starting to type in the
address bar reads the history right away, if it hasn't been read yet. "Update
block lists", in the menu, is still immediate.

SECURITY UPDATES
The engine (WebView2, the same as Edge) is updated by Windows by itself, with the
same security fixes as Edge. Akauan only uses the new version after reopening:
when it arrives, a blue bar "Engine security update ready" appears with the
button "Reopen now" (tabs come back as they are). The version in use appears in
menu (⋯) > About Akauan.

TOP BAR (ARRANGE IT YOUR WAY)
Everything on the bar can move: back and forward (they move together), reload,
PDF, reader mode, split screen, blocking, the hidden extensions button and the
extension buttons. Click, hold and drag sideways; a button can go from one side
of the address bar to the other (drag it past the middle of the bar). The order
is saved. The menu (⋯) always stays in the right corner, so it never disappears.
Address bar width: put the mouse on the margin right before or right after it
(the cursor becomes ↔) and drag. The leftover space stays on the side you
shrank (you can leave the bar in the middle, for example). Double-click the
margin to go back to full width.
With the address bar shrunk, there is free space: a button dropped there stays
exactly where you dropped it, and the others don't move (they are only pushed if
you drop a button on top of them). The address bar holds the buttons like a
wall: to move to the other side, drag past its middle. If the window changes
width, the spaces between buttons follow proportionally.
With the bar at full width there is no free space, and dragging only changes the
order.
Hide a button: right-click it > Hide this button (works for back/forward,
reload, PDF, reader, split screen, downloads and the shield; the ⋯ menu never
disappears). To show it again: menu (⋯) > Show hidden buttons, or right-click
an empty space on the bar (or the address bar margin) > Show the button...
Keyboard shortcuts keep working for hidden buttons.
Downloads button: opens the folder where the browser saves downloads.
Right-click: "See recent downloads" (the engine's list, with progress).
To undo everything: right-click an empty space on the bar (or the margin) >
Restore the toolbar to how it was originally.

SHORTCUTS
Ctrl+T new tab · Ctrl+W close · Ctrl+Shift+T reopen the last closed tab
Ctrl+Shift+N new private window
Ctrl+Tab / Ctrl+Shift+Tab switch tabs · Ctrl+1…9 go to tab
Ctrl+L, Alt+D or F6 go to the address bar · F11 full screen
Shift+Esc task manager (CPU and memory of each tab)
Ctrl+D save or edit the page's bookmark · Ctrl+Shift+B show/hide the bar
Ctrl+H history · Alt+Enter in the address bar opens in a new tab
Shift+Del on a highlighted suggestion deletes it from history
Ctrl+F find in page · Ctrl+P print · Ctrl+ +/- zoom · F12 developer tools
F9 reader mode (again to exit)

In videos: S slows down, D speeds up, R back to normal, Z back 10 s, X forward
10 s.

READER MODE
The glasses button on the bar (or F9) on a news article: the page becomes just
the title, text and photos, with no ads, videos or site scripts (the CPU stays
practically idle). The word filter also applies there. F9 again, or Back,
returns to the page.

CLEAN LINKS AND DEFENSES AGAINST AD BLOCKER DETECTION (ideas from Brave)
- Links from Google, Facebook, Instagram, YouTube, Bing and others that go
  through a redirect address go straight to the destination: faster, and the
  tracker doesn't learn about the click.
- Tracking parameters (utm_..., fbclid, gclid and the like) are removed from
  the address.
- "+js" rules from the lists: small defenses that run before the site's scripts
  and disarm "turn off your ad blocker" and similar notices from the inside. They
  only apply on sites that have a rule; they don't run on protected sites or with
  the shield off.
- Leftover dark overlay: when one of those notices disappears (hidden by Akauan
  or by the lists) but the darkened background that was behind it keeps covering
  the page, Akauan removes the overlay and restores scrolling. It only acts on a
  fixed layer, covering the screen, darkened or blurred and with nothing inside;
  the overlay of a real open window (a login, for example) stays.
- Trackers disguised as a subdomain of the site itself are blocked by an AdGuard
  list (along with the trackers list).
- uBlock Origin lists (uAssets project): the general rules, quick fixes (checked
  once a day) and unbreaks for sites that the other lists break. These are rules
  maintained by the community for sites the common lists don't cover. Only the
  rules made for full uBlock in a desktop browser are used (the Firefox, Safari
  and mobile ones are left out). When only element-hiding or "+js" rules change,
  the engine rules aren't even rebuilt. To turn off: Settings > Blocking.
- When copying a link (right-click > Copy link, or the whole address from the
  bar), the version without tracking is copied. Copying just part of it changes
  nothing.
To turn off link cleaning: Settings > Blocking.

NOTIFICATIONS
A site that asks to send notifications by itself, when the page opens or
scrolls, silently gets a "no". If the request comes from your click ("Turn on
notifications" on WhatsApp Web, for example), the question appears normally.
Sites you have already allowed keep working.

FAST BROWSING
- Instant click: when you press the mouse button on a link to the same site,
  Akauan already builds the page; when you release it, the page appears ready.
  It doesn't apply on sites that change pages by themselves (YouTube, WhatsApp
  Web, Gmail and the like), where it would be wasted work, nor on sign-out or
  delete links. It turns off along with prefetching (Settings > Performance) and
  on battery.
- Minimized window: the active tab's page stops being drawn and uses almost
  nothing. Music and calls keep going; uploads in progress too.
- Back: the engine can bring the previous page ready from memory, without
  reloading. The "Diagnostics for this page", in the line "how this page
  arrived", show whether it came ready from the click, came back from memory or,
  if it was reloaded, why.

AUTOMATIC OPTIMIZER
Tabs you have left aside freeze by themselves after a few minutes (the time is
in Settings > Performance). The optimizer does it sooner for the ones that keep
working while hidden: every 30 seconds, if there are hidden tabs awake, Akauan
measures how much processor each one used. Those above 10% of a core (or 3% for
a whole minute) freeze right away. Tabs playing audio and the tab you are looking
at are never touched. Without hidden tabs, it doesn't even measure. What it did
appears in (⋯) > More tools > Diagnostics for this page. It can be turned off in
Settings > Performance.

EXTENSIONS
Menu (⋯) > Extensions… Paste the extension's link from the Chrome Web Store (or
Edge Add-ons) and click Install. You can also open the extension's store page
here in Akauan: "Install this extension in Akauan?" appears at the top of the
page. Akauan downloads the package from the store itself, checks that it really
is the requested extension and hands it to the engine. With the first extension,
the engine needs to be reopened once ("Reopen now").
Each installed extension becomes a button on the bar, next to PDF, reader and the
shield (with its icon; it can be dragged like the others). A click opens the
extension's window (or its options, if it has no window). Right-click offers
"Options" and "Hide extension". Hidden ones go into the puzzle piece, which only
appears when there is a hidden one. In the Extensions window you can turn them on
or off, show or hide them on the bar, open their options and remove them. New
versions are downloaded once a week and take effect the next time Akauan starts,
without losing the extension's settings.
An extension's right-click items appear in the page menu and in its button's menu.
The side panel opens on the right (drag the divider to change the width). Akauan's
shortcuts take precedence over those of extensions. Extensions do not run in the
private window or in tabs of another account, and on protected sites clicking the
button gives no access to the page.
Limits: extensions in the old format (Manifest V2, such as classic uBlock Origin)
no longer work; those that depend on signing in to Chrome (the browser's Google
account) or on Chrome's bookmarks or history may not work or may only half work.
User scripts that build code on the fly ("eval") in the isolated world are blocked
by the engine. Tab groups are accepted, but are not shown in the tab strip.

TRANSLATE PAGES
On pages in another language, a globe appears in the address bar. A click opens
the page through Google Translate (the same service as Chrome), already in the
interface language; links clicked there stay translated. Another click on the
globe goes back to the original. It is also in the page's right-click menu.
"Always translate" makes pages in that language open translated. Google sees
the page you translate, and pages that require a login don't work through the
translator (it opens the page without your session). To adjust: Settings >
General > Translation.

LIGHTER YOUTUBE
Turns off "ambient mode" (the colored glow around the video, which copies its
image all the time) and button animations. If YouTube changes something, the
effect just comes back; nothing breaks. Along with AV1 blocking (videos come in
VP9 or H.264, decoded by the graphics card), it is in Settings > Video.

MUSIC ON THE TASKBAR (MINI PLAYER)
With sound playing in a tab (YouTube, Spotify, radio...), the Akauan icon on the
taskbar gets a green ▶ mark. Hover over the icon: the Akauan thumbnail appears
with three buttons below it: previous, play/pause and next.
You can control the music with Akauan minimized, without opening the window.
The buttons act on the tab that played last, even if it isn't the one on screen,
and stay there after pausing (so you can play again).
Next and previous work on YouTube, YouTube Music, Spotify and SoundCloud. On
other sites, "previous" goes back to the start and "next" is grayed out. Players
inside a frame from another site (a video embedded in a news article, for
example) may not obey play/pause.
Cost: none. Windows draws the buttons; Akauan only updates them when sound starts
or stops (grouping the notices: at most once every 0.4 seconds, and only when
something changes). To turn off: Settings > Music on the taskbar.

SPLIT SCREEN
Two tabs side by side in the same window. Ways to split:
  • the split screen button on the bar (next to PDF, reader and the shield), or
    menu (⋯) > Split screen: opens a new tab on the right, ready for you to type
    the address. With the screen split, the button is colored and shows which
    half is current; clicking it again undoes it. Right-click it: more options
    (swap sides, undo). It can also be dragged to another place among the others;
  • right-click a tab > Show next to the current tab;
  • right-click a link > Open link in split screen (with the screen already
    split: Open link in the other half of the screen).
The address bar, the title and the buttons follow the half you clicked, marked
by a colored line at the top. The two tabs of the pair get a colored stroke on
the tab strip. Drag the divider in the middle to change the size (double-click
goes back to half and half).
Clicking a tab outside the pair shows it full screen; clicking one of the two
splits again. To undo: menu (⋯) > Undo split screen, or right-click one of the
tabs of the pair (where there is also "Swap sides"). Closing one of the halves
also undoes it. A full-screen video in one of the halves fills the whole window
while it lasts.
Cost: none when the screen isn't split. When split, both tabs draw at the same
time, and neither is frozen while it is visible.

TWO ACCOUNTS ON THE SAME SITE (TABS WITH ANOTHER ACCOUNT)
Two WhatsApps, two Gmails, two Instagrams open at the same time, each with its
own login. Right-click the tab > "Open this site with another account" >
Account 2, 3 or 4 (in a new tab or "side by side", in split screen). Or menu (⋯)
> New tab with another account.
A tab with another account has a colored dot with the number on its icon. Each
account keeps its own cookies and logins on disk: when Akauan reopens, the tab
comes back in the same account and stays signed in. Links opened from it stay in
the same account.
Cost: that of a regular tab.
What belongs only to the main account: extensions and saved passwords. Ad
blocking applies to all of them: the engine rules are also installed in each
account and, after passing the test in that account, the engine blocks by
itself.

PRIVATE WINDOW
Ctrl+Shift+N or menu (⋯) > New private window. On a link, right-click > "Open
link in a private window" (it goes to the private window that is already open,
as in Chrome).
The private window is dark purple, with "(private)" in its taskbar name, so it
isn't mistaken for a normal window.
What disappears when the last private window closes: cookies, logins, cache and
everything sites stored. What Akauan doesn't record in it: history, session
(private tabs don't come back when reopening), site icons, seen prices, store
ages and the offer to save a card.
What still applies: ad blocking (Akauan tests whether the engine's blocking
works in the private window; if it does, the engine blocks by itself; if not,
Akauan does the blocking), bookmarks (the ones you create stay saved) and
downloads (they stay in the downloads folder, as in Chrome).
Extensions don't run in the private window.
Extra protections in the private window (adult, movie and betting sites abuse
ads and scams):
  • pop-under: a click outside a link that opens another site behind is
    stopped (the pop-up blocked notice on the bar lets you open it anyway). Login
    and payment windows (Google, Microsoft, PayPal, gov.br...) open normally;
  • the tab can't be swapped for another site by itself right after a pop-up;
  • a program or compressed file (.exe, .msi, .zip...) only downloads after you
    confirm; a download that starts without your click is stopped;
  • a page that opens alerts nonstop ("your PC is infected"): after 2 alerts in
    10 seconds, the next ones don't appear, and the site can't lock the keyboard
    in full screen;
  • notifications: always refused.
Closing the normal window with a private one open: the normal one leaves the
screen (its tabs come back when Akauan reopens) and Akauan only quits when the
last private window closes. Opening Akauan again in the meantime brings the
normal window back.
Private browsing hides your browsing from people who use the same computer; it
doesn't hide it from sites, your internet provider or your company's network.

EDIT PDF (HIGHLIGHTER, TEXT BOX, DRAWING)
The engine's PDF reader (the same as Edge) comes, in WebView2, with the
annotation tools turned off by Microsoft itself. That is why Akauan includes the
Firefox PDF editor (PDF.js, by Mozilla).
With a PDF open, the PDF button on the bar becomes a colored pencil ("Edit this
PDF"): the same file opens in the editor, in a tab next to it. The first time a
PDF opens (each time Akauan is opened), a notice above the page offers the same,
until you choose "Don't show again". In the editor:
  • Highlight: select the text and click "Highlight", or use the tool on the
    bar; you can change the color;
  • Text: click the page and write (color and size adjustable);
  • Freehand drawing and Image;
  • Save (floppy disk icon with an arrow) creates a real PDF with the
    annotations, which opens the same in any reader (Adobe, Edge...). It goes to
    the downloads folder.
PDF from a site with a login (a court, a bank): Akauan gets the file using the
tab's own session. If the site doesn't deliver the PDF again (some generate the
file only once), save the PDF and open it by right-clicking the PDF button >
"Edit a PDF from the computer…" (also in the ⋯ menu).
The editor runs inside Akauan, at an internal address (https://pdf.akauan/),
without internet: the file doesn't leave the computer. Cost: none until you click
edit; normal reading stays in the engine's reader, which is the lightest.

SEARCH THE SELECTED TEXT
Select some text and right-click: 'Search the web for "..."' opens the search in
a new tab, next to the current one, in the search engine chosen in Settings
(Google, Bing or DuckDuckGo). It also works with text selected inside fields.

"SIGN IN WITH GOOGLE" WINDOW
That small window some sites open in the corner ("Sign in to the site with
google.com") also closes with a click anywhere outside it, or with Esc, not
only on the X. The click still counts for the page (if it is on a link, the link
opens).

PASSWORDS
Menu (⋯) > Passwords… Opens a screen with the passwords you told the browser to
save (the same ones the engine keeps, the same vault as Edge). Windows asks for
a confirmation (Windows Hello: face, fingerprint or PIN) before showing the
passwords; if Hello isn't set up on the computer, Akauan warns you and asks
whether to open anyway. On the screen you can search, show or hide the password,
copy the username or the password (the copy is cleared from the clipboard after
45 seconds), open the site and delete a login.
Delete: the login disappears from the list right away, but only leaves the
actual vault the next time Akauan opens (while it is open, the engine holds the
file).
Export…: saves everything to a CSV file (the same format Chrome and Edge import).
Warning: that file is NOT protected, with the passwords in plain sight; use it
only to move them to another manager and delete it afterwards.
Akauan also keeps its own copy of the passwords, protected by your Windows
account, updated every time you open the screen. It works as a backup: if one
day Microsoft changes how the engine stores passwords and Akauan can no longer
read the new ones, the screen warns you and keeps showing the ones it had already
read.
Saving new passwords and filling them in on sites is still done by the engine
itself, as always; this screen is only for viewing, copying, deleting and
exporting.

CARDS
The Edge engine used by Akauan doesn't store cards (in WebView2 Microsoft leaves
that off), so Akauan stores them on its own, in a file protected by your Windows
account. The security code (CVV) is never stored: you type it each time.
Fill in: when you click the card field at a checkout, a bar appears above the
page: "Fill in with card Visa •••• 1234? The details go to
payment.example.com". Windows asks for the PIN, fingerprint or face, and Akauan
fills in the number, name and expiration; the cursor goes to the security code.
It also works in the small windows of payment providers (Mercado Pago,
PagSeguro, Stripe and others), which sit inside the store's page.
Protections: only on secure pages (https), only in visible fields (hidden fields
are a known trick to "fish" the autofill) and only on the site shown in the bar;
no other frame on the page receives the card.
Save: after typing a new card and paying, Akauan asks whether to save it.
"Never on this site" turns the question off for that store.
View, edit and delete: menu (⋯) > Cards… (the list shows only the end of the
number).
To turn off: Settings > General > Cards.
Large stores (Amazon, Mercado Livre, Magalu) already keep the card in your
account with them; filling in helps more in smaller stores and guest checkouts.
Windows account protection: it stops another person on the computer or someone
who copies the file; it doesn't stop malware running in your account (same as
Edge and Chrome).

COMPARE PRICE
On a product page, a tag appears in the address bar (next to the star). A click
searches for the product in the shopping tab of Google or Bing, in a new tab,
with prices from several stores side by side (on DuckDuckGo, which has no such
tab, a normal search). On Google, when the store provides the barcode, the search
uses the code, which finds the same product in every store. The first time on
each store, a discreet notice also appears above the page ("Don't show this
notice again" turns it off and leaves only the tag).
The option is also in the page's right-click menu. Right-clicking the tag offers
"Don't show on this store". Akauan recognizes the product from the data the
store itself publishes (on Amazon, from the page title); it doesn't look anything
up by itself, earns no commission and has no partnership with any site. To turn
off: Settings > General > Shopping.

CHECK PIX AND BOLETO BEFORE PAYING
Pix and boleto are Brazilian payment methods. When a page shows a Pix
copy-and-paste code (the same content as the QR code) or a boleto payment line,
or when you copy one, Akauan reads what is written in the code and shows it in a
bar: the amount, who the code says gets paid, the city, the key type (CNPJ, CPF,
phone, email, random or a charge generated by the bank), the boleto's bank and
the due date. "See details" shows everything.
It warns prominently when: the key is a CPF, phone or email (the recipient is a
person, not a store); the Pix code or the payment line doesn't match its own
check digits (they were altered).
Everything is calculated on your computer; nothing is sent. CPF, phone and email
appear partly hidden.
Limits: the name inside the Pix code is written by whoever generated the code;
the real name is confirmed by your bank app when you pay. The boleto line doesn't
include the recipient's name (only bank, amount and due date). And Akauan reads
the code as text, not the QR image: if the page shows only the image, without the
copy-and-paste code, there is no warning.
To turn off: Settings > Check Pix and boleto before paying.

ADDRESS THAT IMITATES A WELL-KNOWN BRAND (ANTI-SCAM)
"correios-rastreio-taxa.com", "gov-br-regularize.net",
"itau.com.br.conta-segura.com", "bradesc0.com": addresses that use (or imitate
with a swapped letter) the name of a bank, gov.br, Detran, Correios, a store or a
service often imitated in Brazil, without being the official site. When you open
such a site, Akauan warns you, says which is the official address and offers to
open it.
To avoid bothering you with legitimate sites (another company of the same group,
a partner, a fan page), the warning only appears if the site was registered less
than 1 year ago: fake pages live for days or weeks. If the age can't be checked,
the warning only applies to banks, government, Correios and names with a swapped
letter.
The name check is done on your computer. The age lookup (only for these few
sites) goes to the public domain registry, as in the new-store alert. "I trust
this site" makes the warning not come back.
To turn off: Settings > Warn when the address uses the name of a bank...

NEW-STORE ALERT (ANTI-SCAM)
On a product page, and when filling in a card, Akauan checks when the site was
registered. If it was less than 90 days ago, a warning appears:
  "⚠ Warning: the site example.com was registered 12 days ago (on 10/28/2026).
   Stores created recently are common in scams: check the company and its
   reputation before paying."
with the buttons "Look up its reputation" and "Compare price in other stores".
In the card offer, the same alert comes at the start of the sentence. Once per
site while Akauan is open.
The date comes from the official registry: Registro.br for .br sites and, for
the others (.com, .shop, .store...), the server that the public IANA index points
to. Only the site name is sent, and only at those two moments. The answer is kept
on this computer (it doesn't ask again on every visit).
Limits: stores built inside large platforms with the platform's own address
(storex.platform.com) have no date of their own; and an old store is not, for
that reason, a guarantee of anything. To turn off: Settings > General > Shopping.

PRICE MEMORY ("HONEST BLACK FRIDAY")
When you open a product page, Akauan notes the price (one per day), only on this
computer. If you come back to the product and the price has changed, the notice
above the page says:
  "You saw this product for R$ 1,899.00 on Oct 3 (today: R$ 2,099.00)."
(the "discount" that is more expensive than what you have already seen), or:
  "Price drop: you saw this product for R$ 2,110.00 on Nov 28 (today:
   R$ 1,749.00)."
Differences under 2% don't trigger a notice. The notice appears once per product
while Akauan is open and also offers "Compare price in other stores".
The history is on the shopping tag in the address bar: hovering over it, the tip
shows the lowest price you have seen (and today's); a click opens the list of
prices you've seen, with the lowest marked, and "Compare price in other stores".
On a product you are seeing for the first time, a click compares right away, and
the tip confirms the price was read ("Today's price noted: ..."); if it doesn't
show the price, Akauan couldn't read the price on that store.
Prices are noted even on stores with "Don't show on this store" (only the notice
is left out). Nothing leaves the computer. Products not seen for 6 months are
deleted by themselves; "Clear all history" also deletes the prices. To turn off
or delete: Settings > General > Shopping.

SAVE AS PDF
"PDF" button on the bar (next to reader mode), or right-click the page > "Save
page as PDF…". The "Save as" window opens with the page title as the name. When
saved, the PDF opens right away in a new tab next to it. The notice just above
the page offers Open folder and "Don't ask again": from then on, PDFs go
straight to the same folder, without asking (to choose again: "Choose the folder
again" in the notice, or Settings > General > "When saving as PDF, ask where to
save").
In reader mode (F9), the PDF has only the article's text and photos.
Photos that the site only loads when you scroll to them may be left out if you
haven't passed them.

RECORD PROCESSOR PEAKS
To find out where a CPU "up and down" comes from without having to catch the
peak: menu (⋯) > More tools > Record processor peaks (10 min). Use Akauan as
usual. Every 5 seconds it notes how much each process used (each page with the
tab's name, the graphics card, the engine services, Akauan itself) and how much
the whole of Windows used. At the end (or in ⋯ > More tools > Stop peak
recording) a window opens with the report showing only the peaks, with buttons to
copy or save it to a file. When off, it costs nothing.

TEST DNS
Menu (⋯) > More tools > "Test DNS…" > Test. In a few seconds, it compares the DNS
the computer uses now with ten public DNS servers (Cloudflare, Google, Quad9,
OpenDNS, Control D, DNS.SB, AdGuard with and without filtering, CleanBrowsing and
Comodo): how long each takes to answer and how close the video and image servers
it points to are (providers often have YouTube and Netflix servers inside their
own network, and a faster DNS may send you to servers farther away). It only
recommends switching when the difference is worth it, and shows how to do it in
Windows. It changes nothing by itself and doesn't run in the background. With a
VPN on, the result applies to the VPN: to decide about your own internet, test
with it off.

COVERED WINDOW (GAMES AND FULL-SCREEN VIDEOS)
When another window covers all of Akauan (a game or full-screen video, or
another program maximized on the same monitor), the page is hidden as when
minimized: it stops drawing, and the processor and graphics card are left for
what is in front. Sound keeps playing. When you come back to Akauan, the page
comes back instantly. If the other window just moves out of the way (without you
clicking Akauan), the page comes back within 1 second; after half a minute
covered, within 3 seconds. Apart from that Akauan doesn't keep checking anything:
Windows reports each window change.
To turn off: Settings > Performance.

SCREEN READERS
To save CPU, Akauan turns off the "accessible copy" of pages that the engine
builds for screen readers. Some common programs (magnifier, voice control,
utilities that read the screen) turn this feature on without needing it, and then
each page costs more processing. If Windows reports an active screen reader
(NVDA, JAWS, Narrator) when Akauan opens, the feature stays on by itself for that
session. Screen reader users can leave it always on in Settings > Performance.
Sites and reader mode don't change.

ANIMATED IMAGES
Settings > Performance > "Animated images (GIF and the like) play once and
stop": animated GIFs and banners play one loop and stop (less CPU). It takes
effect when Akauan reopens.

WHERE THINGS ARE
- Filtered words, lists, video, performance: menu (⋯) > Settings.
- Bookmarks: click a folder on the bar (or the "›") to open the list, which
  scrolls with the mouse wheel and the arrow keys; subfolders open beside it.
  Right-click a bookmark to edit, delete or move it; a middle click opens it in a
  new tab without closing the list.
- Rearrange: drag a bookmark on the bar or inside an open list; the blue line
  shows where it will go. Dropping in the middle of a folder (or on "Other
  bookmarks") puts it inside. In the list, near the edge it scrolls by itself and
  Esc cancels. Dropping far from the bar or the list cancels.
- Tabs: drag a tab left or right to change its position.
- Window: tabs sit where the title bar would be, as in Edge. Drag the empty space
  next to the tabs to move the window; a double-click there maximizes or
  restores it. Hover over the maximize button to see the Windows 11 layouts.
- Search suggestions can be turned off in Settings > General.
- Turn blocking off on a site: click the shield next to the address bar.
- Hide part of a page: right-click > "Hide this element", or menu > "Hide
  element…".
- See what was hidden on the current page: menu > "Show hidden content on this
  page".

YOUR DATA
(Store version: in the package folder, see "INSTALLED FROM THE MICROSOFT STORE?".)
Everything is in %LOCALAPPDATA%\Pluma (the browser's old name stayed on the
folder, so nobody lost anything in the name change): settings, session,
favoritos.json, historico.db, icons, lists, and passwords and cookies in the
Perfil subfolder).
History can be cleared in menu (⋯) > History > "Clear all history".

UNINSTALL
Store version: Windows Settings > Apps > Installed apps > Akauan > Uninstall (the
data goes with it). Zip version:
If Akauan is in the Windows list of browsers, first switch the default browser to
another one and use Settings > General > "Remove Akauan from the Windows list of
browsers". Then delete the Akauan folder and the %LOCALAPPDATA%\Pluma folder.

TROUBLESHOOTING
Errors are logged in %LOCALAPPDATA%\Pluma\erros.log (in the Store version, in the
erros.log of the data folder shown in About Akauan).
A site with an ad or notice that won't go away: menu (⋯) > More tools >
"Diagnostics for this page". The report opens in a window, with buttons to copy
or save it to a file, to send along with your request for help.
Startup time: menu (⋯) > About Akauan shows how long the last start took; the last
30 are in %LOCALAPPDATA%\Pluma\abertura.log.
Blocking inside the engine: Akauan tests it at start and, if it works, the engine
itself blocks the ads (lighter). If some site behaves strangely, uncheck "Block
inside the engine" in Settings > Blocking and reopen Akauan.
If visual glitches appear (blocks or flickering), uncheck "Zero-copy
rasterization" in Settings > Performance and reopen Akauan.

TEST VERSION
The folder that contains the "canal-teste" file is the test version ("Akauan
Teste"). It keeps everything in %LOCALAPPDATA%\Pluma Teste, separate from the
normal Akauan, and both can be open at the same time. It is for trying new
versions without touching your everyday tabs, bookmarks and passwords. Data
doesn't move from one to the other.

LICENSE
Akauan is free software, under the GNU General Public License (GPL), version 3 or
later: you can use, study, modify and redistribute it. Full text in LICENSE.txt;
third-party components in THIRD-PARTY-NOTICES.txt. Both also open from menu (⋯) >
About Akauan.

CONTACT AND WEBSITE
Questions, bugs and suggestions: support@akauan.app.
Website: https://akauan.app · Source code: https://github.com/akauan-dev/Akauan

CREDITS
Reader mode uses Readability.js (Mozilla, Apache License 2.0).
