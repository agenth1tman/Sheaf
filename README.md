# Sheaf

A PDF and image workshop and a handwritten notebook for Windows that works offline: take notes with a pen on lined,
grid or dotted paper and search your handwriting; edit, draw, comment, fill and sign, redact, scan and organize PDFs;
open a picture or start a blank one and export it as an image or a PDF; convert, compress and protect files in
batches. No account, nothing uploaded, one exe.

![Home](docs/screenshots/home.png)

## Why Sheaf

- **Your files stay on your PC.** Web PDF services upload every document to their servers; Sheaf never sends
  anything anywhere. Redact a contract, sign a lease or edit a scan of your passport without it leaving the machine.
- **No subscription, no daily limits, no watermark.** Everything is free and open source under the GNU AGPL.
- **An editor, not just a viewer.** Most free PDF apps stop at highlighting and a signature. Sheaf has the tools of a
  drawing app: a vector pen, point-by-point editing of any shape, nine kinds of pen and brush, erasers, layers and
  groups, turning, flipping and cropping, align and distribute, and pictures you can crop, round, fade and recolour.
- **Notebooks you write in.** Shelves of notebooks with covers, ruled, grid, dotted, Cornell or music paper, pages that
  appear as you write, sections, and search that finds your handwriting. Each notebook is an ordinary PDF that saves
  itself, so it opens in any app.
- **What you add stays editable.** Save, reopen the PDF in Sheaf later, and every shape, text box and drawing can
  still be moved or changed. Every other app shows the same page, flattened in place.
- **Real redaction.** Marked words are taken out of the PDF's text, not covered with a box that can be lifted off.
- **Pictures too.** Open a PNG or JPEG, or start a blank image at any size, edit it with the same tools, and export
  it as PNG (transparency kept), JPEG or PDF.
- **Fast and small.** One self-contained exe that starts in under a second. Nothing to install, nothing running in the
  background.

## Notes

Home has a **Notebooks** shelf above Recent. **New Notebook** asks for a name, a cover colour, the paper (plain,
lined, narrow lined, grid, maths grid, dotted, Cornell notes or music, in white, cream, pale blue, pale green or
dark) and the page size. Notebooks open with the pen ready, on the page you left them at.

| A notebook | Ruler, protractor and compass |
| --- | --- |
| ![A notebook](docs/screenshots/notebook.png) | ![The protractor on a page](docs/screenshots/notebook-tools.png) |

- **Saves as you write.** A notebook saves itself a few seconds after you stop (at least every 20 seconds while you
  keep going), and when its tab closes; the Save button says Saved. Saving writes beside the file and then swaps it
  in, so a crash or power cut never leaves half a notebook. **Turn Autosave Off** in the bottom bar makes notebooks
  wait for Save; on an ordinary PDF the same button turns saving-as-you-go on.
- **Pages as you go.** Below the last page is the next sheet: click it, or just start writing on it, and it becomes a
  page with the same paper.
- **Paper.** Choose the ruling, its spacing and its colour for a page in the Properties panel (with nothing chosen), or
  for several from the Pages bar or a right-click on the thumbnails; **Apply to All Pages** does every blank page.
  The paper stays editable after saving: reopen the notebook and change it.
- **Sections.** Right-click a page in the thumbnails and **Start a Section Here**. Sections show as tags on the
  thumbnails and as bookmarks in every PDF reader.
- **Shelves.** **New Shelf** makes a folder in the library. Drag a notebook onto a shelf to put it there, and onto
  **All Notebooks** inside a shelf to take it out; the notebooks slide out of a shelf as it opens and back in as it
  closes. Right-click a notebook to rename it, change its cover, move it or send it to the Recycle Bin. The library is
  `Sheaf Notebooks` in your user folder unless you pick another in Settings (a OneDrive folder keeps notebooks on your
  other PCs too). It isn't in Documents, which Windows' ransomware protection guards against apps it doesn't know.
- **PDFs as notebooks.** **Add a PDF**, or drop PDFs on the notebooks, to make notebooks of them (copies; the PDFs stay
  as they are); in an open PDF, **File › Make a Notebook of This**.
- **Writing with a pen.** Pressure changes the line. Once a pen has been used, fingers scroll and pinch to zoom instead
  of drawing (**Pen Only** on the pen's bar, or in Settings), and a hand resting on the screen while the pen is near is
  ignored. Turn the pen over to erase whole strokes; its side button picks the lasso.
- **Five kept pens.** The pen's bar shows five pens: click one or press 1 to 5. Right-click a slot to keep the pen in
  use there.
- **Lasso (Q).** Draw a loop round handwriting to choose it, then drag it, resize it or change its colour.
- **Ruler, protractor and compass.** On the pen's bar. They lie over the page with real centimetre, inch and degree
  scales; drag one to move it, turn it by its knob or the mouse wheel, or right-click it to type an angle (or a
  compass's radius). Write along the ruler's edge for a straight
  line, from the protractor's centre for a line at a whole number of degrees, round its edge for an arc; open the
  compass by its pencil end and draw round for a circle or an arc. A label shows the length, angle or radius.
- **Tidy handwriting.** Choose some writing (the lasso is quickest) and press **Tidy**: each line is levelled, its
  words set on one baseline at one size with even gaps, on the page's ruled line, and the shake smoothed out; the
  letters stay yours. **Tidy As You Write** on the pen's bar does it a moment after each pause, and **To Text** turns
  writing into a text box of what it says. Ctrl+Z undoes any of them.
- **Drawing tablets.** XP-Pen, Wacom, Huion and other tablets draw with pressure, whether their driver's Windows Ink
  option is on or off (Sheaf reads the driver's own pressure, through Wintab, when Windows doesn't report it).
  Windows' pen gestures are off over the page, so holding the pen still never becomes a right-click.
- **Search your handwriting.** Sheaf reads handwriting with the recogniser built into Windows (offline, in the
  handwriting languages installed in Windows' language settings) and saves the words under the ink as hidden text, so
  Edge, Acrobat and other apps find them too. **Ctrl+F** finds words in a file's text, its text boxes and its
  handwriting; the search box on Home looks inside every notebook and opens the page with the words marked.

## The editor

Documents open in tabs, each in one of five modes: **Edit**, **Comment**, **Fill & Sign**, **Redact** and **Pages**.
Switch with the bar at the top, or grab its highlight and flick it to the one you want.
On an upright or narrow window (a tablet turned portrait), the bars at the top take two rows so every button shows,
or stay on one row that scrolls sideways (Settings › Toolbars), fading from one layout to the other as the window turns.

| Edit | Fill & Sign | Redact |
| --- | --- | --- |
| ![Edit](docs/screenshots/edit.png) | ![Fill & Sign](docs/screenshots/fill-and-sign.png) | ![Redact](docs/screenshots/redact.png) |

### Drawing and shapes

- **Shapes:** rectangle, ellipse, triangle, semicircle, pie (any angle), star, heart and parallelogram. Rounded or
  perfectly sharp corners, any outline width (or none), fill, opacity. Shift keeps them square.
- **Lines, arrows and curves:** choose each end (arrow, triangle, dot, bar or none). Curves pass through their points:
  click a chosen curve to add a point, drag points to bend it, Delete or double-click a point to take it out.
- **Path Pen (B)**, as in a vector app: click for corners, drag for curves, click the first point to close the shape;
  Enter or a double-click ends an open path, Backspace takes back the last point, Shift keeps to 45°.
- **Vertex Select (D)** edits the points of any shape, line or drawing, like Illustrator's direct selection:
  - Drag points (Shift-click or draw a box to pick several) and their curve handles. A smooth point stays smooth;
    hold Alt to break it into a corner.
  - Alt-drag a point to pull out handles, Alt-click to switch it between smooth and corner.
  - Double-click the outline to add a point; Delete takes points out; the arrows nudge them.
  - Right-click for Make Smooth, Make Corner, Close Path and Open Path.
  - A rectangle, ellipse, star or other shape becomes an editable path when one of its points is first moved.
- **Eight pens and brushes**, picked from a tray that shows each one's stroke in your colour:
  - **Pen:** a steady line.
  - **Pencil:** grainy, like graphite.
  - **Marker:** bold and solid.
  - **Highlighter:** wide and see-through. Across text it follows the lines; off the text it follows your hand.
  - **Brush:** swells and tapers.
  - **Crayon:** waxy, with the paper showing through.
  - **Paint Brush:** a row of bristles that run dry towards the end.
  - **Watercolour:** thin washes that deepen where they overlap.
  - **Calligraphy:** a broad nib at 45°, thick and thin as the stroke turns.

  A stylus's pressure changes the width, and every pen looks the same in the saved PDF as on screen. A click leaves a
  dot; Shift+click draws a straight line on from where the last stroke ended.
- **Two erasers (E):** the Eraser rubs out parts of drawings, shapes, lines and pictures at the size you set; the
  Stroke Eraser removes whatever it touches. Neither touches text. Shift+click erases in a straight line.
- **Hold to snap:** draw a shape and hold still for half a second. A wobbly loop becomes a circle; you also get a
  rectangle (straight or slanted), triangle, semicircle, pie, star (drawn round its points or in one go), heart,
  straight line or curve, still in the pen you drew it with. Handwriting stays handwriting when you pause in the
  middle of a word, and if a pause did turn your stroke into a closed shape, carrying on writing turns it back.
- **Shapes in any pen:** a rectangle can be drawn in pencil or crayon, and arrow heads match their line.

### Text

Text boxes in Geist, Geist Mono, a Windows font or any TrueType font you add from the font list. Bold, italic,
underline, any size (typed or from the slider), left, centre, right or justified, top, middle or bottom of the box,
colour, background, rounded corners. While typing, pick a word and make it bold, italic, underlined or another colour
on its own. Drag across the PDF's own text with Select or Hand (or **Select Text**) to pick it and copy it.

**Maths and science** have their own buttons while you type:

- **Superscript** (Ctrl+Shift+=) and **Subscript** (Ctrl+=) raise or lower the words you pick: x², H₂O.
- **Insert Symbol (Ω):** Greek letters, operators, sets and logic, arrows and units.
- **Insert Equation (√x):** type it the quick way and watch the preview. `x^2` and `e^{-kt}` raise, `v_0` and
  `x_{max}` lower, `\frac{d}{t}` stacks a fraction, `\alpha` `\Delta` `\pi` `\sum` `\int` `\infty` and other names
  give symbols, and `<=` `>=` `!=` `~=` `->` `+-` `*` `sqrt(` give ≤ ≥ ≠ ≈ → ± × √(.

Symbols are written in Segoe UI Symbol, which comes with Windows, so the saved PDF looks the same as the screen.

### Pictures

Place images from a file or by dropping them on the page. Crop (free, square, 4:3 or 16:9), round the corners, fade,
and **recolour**: every visible part takes one colour, transparency kept, so a white icon on a transparent PNG can be
any colour. Huge photos are scaled to a sensible size as they come in (up to 4000 pixels on the long side, about
470 dpi across a page), so the editor stays quick.

**Lift** cuts a rectangle, a freeform area or an outline clicked with the pen out of the page as a picture you can
move: the page and whatever is on it there, a picture lifted before included. The page's paper is left behind, and
the picture and the patch it leaves are grouped.

### Arranging, like Photoshop and Illustrator

- **Turn** anything (shapes, text, pictures, lines and drawings) with the round handle above a selection (Shift for
  15° steps), with the 90° buttons, or by typing an angle. **Flip** across or down. Resizing a turned object follows
  its own sides. **Crop** shapes, lines and drawings as well as pictures.
- **Cut, copy and paste** with the buttons, the right-click menu or the usual keys. Paste lands under the pointer on
  any page of any open document, and takes pictures, image files and text from other apps too. Drag objects onto
  another page to move them there.
- **Resize several objects at once:** choose two or more and one box with handles goes round them all; dragging a
  handle scales them together (Shift keeps the shape at a corner).
- **Align** edges and centres, **distribute** three or more objects evenly, bring forward or to front, send backward
  or to back, all from icon buttons.
- **Layers:**
  - Choose layers like files in Explorer: click, Ctrl+click, Shift+click, Shift with the arrows, Ctrl+A, or drag a
    box from the empty space.
  - Drag layers to reorder them, drop them onto a group to put them in it, or drag them out again.
  - Fold groups away.
  - Rename a layer or a group: double-click its name, press F2, or right-click it.
  - Group, ungroup, hide, duplicate and delete from the icons under the list or by right-clicking.
  - Lock a layer with the padlock next to its eye: it can't be clicked on the page, moved, erased or deleted.
- Shared tool buttons (shapes, lines, lift) open their other tools when held: slide to one and let go.
- **History** lists every step by name; jump back or forward to any of them. Undo and redo cover everything.
- **Zoom (Z):** drag right to zoom in and left to zoom out, about the point you pressed; click to zoom in a step,
  Alt+click or right-click to zoom out. Ctrl+wheel zooms towards the pointer.

### The other modes

| Mode | What you can do |
| --- | --- |
| Comment | Highlight, underline and strike through text (they follow the words you drag across), sticky notes, pens. Comments become real PDF comments, so every reader lists them |
| Fill & Sign | Fill the PDF's form fields from the panel or by clicking them; draw, type or import a signature once and place it anywhere; add text, the date, ticks and crosses |
| Redact | Mark text by dragging across it, or find and mark typed text, email addresses, phone numbers and bank and card numbers: applying takes those letters out of the PDF and leaves the rest of the page as real text. Mark areas with rectangles, ellipses or freeform shapes (and QR codes and barcodes): those pages are redrawn as images, so nothing under a mark survives. Cover with black, white, a colour, pixelation or blur, previewed as they will look |
| Pages | Reorder by dragging or by box-selecting thumbnails, turn, mirror or flip, duplicate, delete, insert blank pages (in a paper colour of your choice) or pages from another PDF (all of them, the odd or even ones, or a list such as `1-3, 5, 8-`), extract pages to a new PDF |

**Save** keeps what you added editable for the next time Sheaf opens the file, or choose **Flatten**. **Export**
also saves the pages as PNG or JPEG images. **Rename** a document by double-clicking its tab: a saved file is renamed
in its folder, and a PDF can be given a title that browsers and PDF readers show instead of the file name.

Home's **Blank PDF** button makes A4, Letter, Legal, A3 or A5 pages, or any size in mm, cm, inches or points, portrait
or landscape, in any paper colour.

## Images

Home's **Image** button opens a picture to edit, or starts a blank one at 1920 × 1080, 1080 × 1080, 1080 × 1920,
1200 × 630, A4 at 150 dpi or any size up to 10000 pixels, on white, a colour or nothing (see-through). The picture
becomes a page exactly its size. Draw, write and place pictures on it with the whole editor, then **Save** exports it
as PNG or JPEG at its own size (Ctrl+S exports to the same file again), or **Export as PDF**. A PNG keeps its
see-through parts.

![Editing a picture](docs/screenshots/image.png)

## Scan and batch tools

**Scan** turns paper into a PDF with a webcam, a scanner (through Windows' own scanning support) or photos you took.
Sheaf finds each page's edges, straightens it, and cleans it up (Auto, Colour, Greyscale, Black & White, Whiteboard
or Original); adjust the corners, turn or retake any page. Saved scans can be made searchable with the text
recognition built into Windows.

| Pages | Scan |
| --- | --- |
| ![Pages](docs/screenshots/pages.png) | ![Scan](docs/screenshots/scan.png) |

**Batch tools** work on many files at once:

| Group | Tools |
| --- | --- |
| Organize | Merge, Split, Extract Pages, Remove Pages, Rotate |
| Edit and review | Add Page Numbers (position, format, font, colour), Add Watermark (text, or an image such as a logo, with size, opacity and angle) |
| Convert | Images to PDF, Word to PDF, Excel to PDF, PowerPoint to PDF, PDF to Images, PDF to Word, PDF to OneNote |
| Protect and optimize | Protect (AES-128 password), Unlock, Compress, Make Searchable (OCR), Remove Hidden Data |

Dark and light themes; choose in Settings. The window fits laptop screens: as it narrows, the editor folds its side
panels away (the buttons at each end of the header bring them back) and Home and the tools tighten up. Screen readers
get a name and role for every control; lists, tabs and choices say which item is current, the page area describes the
page and the selection, and every tool also works from the keyboard.

## Download

1. Download the zip for your PC from the Releases page:
   - **`Sheaf-win-x64.zip`** for most PCs (64-bit Intel or AMD).
   - **`Sheaf-win-arm64.zip`** for Windows on ARM (Snapdragon laptops, Surface Pro X and the like).
   - **`Sheaf-win-x86.zip`** for 32-bit Windows 10.

   Not sure? Settings › System › About shows it under "System type".
2. Unzip it anywhere and run `Sheaf.exe`. There is nothing to install and .NET is not needed.

Works on Windows 10 (version 1809 or later) and Windows 11. The exe isn't code-signed, so SmartScreen may warn the
first time; choose **More info → Run anyway**.

**Sheaf Preview for Windows and Android** comes as a pre-release beside these: `SheafPreview-win-x64.zip` and an
Android APK for phones and tablets (Android 8.0 or later). It has the notebooks and the PDF editor's writing tools,
on the same notebooks and settings as Sheaf, and its text follows the system's text size (and bold text on Android);
its release notes say what it does and doesn't do yet. Its Style panel sits beside the page, or opens as a sheet from
the bottom on a phone, for what is chosen or the tool in hand: colour (with a full colour picker and recent colours),
width, fill, opacity, solid, dashed or dotted lines and line ends; a text box's font, size, bold, italic, underline,
colour and alignment; and a picture's crop, rounded corners, opacity and tint. Shapes, lines and drawings can be in
any of the nine pens, and a pie's sweep is set there too. Its shapes and vector tools match Sheaf's: every shape,
lines with chosen ends, curves through points (drag a point to bend one, tap a chosen curve to add a point), the
Path Pen, Vertex Select (press Select again, twice, or D) and hold to snap. Preview 4 was tried on one real phone (a
Redmi Note 12) and was too slow there. Preview 5 made it much better everywhere but inside a document, where writing
and the pen's menus still lagged on that phone; Preview 6 goes after those (on a phone the pen's settings, the
brushes and Brush Studio are now a sheet of the editor's own, with a grip to drag it away), measured on an emulator
and not yet run on a real device.

Sheaf Preview has a new ink engine. Each finger and pen is tracked on its own, so a hand resting on the screen while
the pen writes draws nothing and doesn't scroll, and a pen landing takes over from a finger. Two fingers tapped
together undo, three redo; any number of fingers pinch and pan, and a flicked page glides on. Before a pen has been
used, fingers write (Settings turns that off); a second finger landing straight after the first turns the pair into
a pinch instead. Lines are smoothed against jitter without rounding corners and drawn as smooth curves even from a
60 Hz screen. What a frame has drawn stays where it is in the next (nothing is guessed ahead of the pen and taken
back), so the line doesn't shiver at the pen as it is written. Streamline (in the pen's settings) lets a line trail
the pen on a short string for calm strokes, each pen has its own pressure curve, and a mouse or finger writes at the
width chosen.
Widths are measured against an A4 page, so the widest pen on a newspaper-size PDF is as bold against its page as on
A4. Only the new part of a stroke is drawn each frame. On Android this has been tried on an emulator, which draws in
software at about ten frames a second; how quickly ink follows a real pen there hasn't been measured yet.

Pages full of ink scroll, zoom and take new strokes quickly: each page in view is kept as a picture of its pixels,
made in the background, so a frame no longer draws every stroke again (on a 50-page notebook of dense writing,
scrolling went from about 8 frames a second to the screen's rate). While the zoom changes the page stretches for a
moment and turns sharp as soon as it is ready. Undo keeps a copy of only the page an edit changes, so finishing a
stroke on a long notebook no longer pauses. The Stroke Eraser takes a stroke where its ink is drawn, at each part's
own width, so the air beside a thin, light or tapered end doesn't count and a quick sweep across a line still
catches it. The lasso always draws a new loop, even when it starts on ink; what it chose moves as one picture, and
resizing handwriting keeps its proportions from the corners (Shift lets the sides go their own ways) with the lines
growing or shrinking with it. Hold to snap fits shapes more faithfully: a box drawn upright stays upright, a
semicircle with a wobbly flat side is still a semicircle, and a line or a triangle's side within 4° of level or
upright is made exactly so. Each pen in the pen case has its own Streamline as well as Thinner When Fast, Taper and
Pressure. The page eases across as the page strip and the Style panel slide in and out.

Sheaf Preview's editor has a calm bar across the top for the document (undo and redo, pages, adding a page, find, zoom,
style and more) and a dock at the bottom for the hand's tools: select, the pen case, eraser, shapes, text and image.
The pen case holds five pens drawn as pens in their own colour and kind; the chosen one rises out of the case. Tap a
pen to pick it, tap it again for its settings (kind, three widths, colour, opacity, and how it feels), drag it sideways
to move it in the case. Above the dock, a strip holds the tool's quick options (a pen's widths and colours, the
eraser's two kinds, the shape and its colour). A tool's second tap opens all its options. The pens and brushes come
in five sets, as in a painting app's library, each with a live stroke: **Writing** (Fountain Pen, Ballpoint,
Fineliner, Pencil, Highlighter, Marker), **Inking** (Ink Brush, Brush Pen, Calligraphy), **Sketching** (6B Pencil,
Charcoal, Crayon), **Painting** (Gouache, Watercolour) and **Airbrush** (Soft Airbrush, Spray). Lines come alive
without pressure too: with a mouse or a finger a line is thinner where the hand moves fast, fuller where it slows and
turns, and comes to a point at both ends, each pen by its own amount (a Fineliner not at all). With a pen, pressure and
speed are mixed. Grainy and soft brushes (charcoal, crayon, airbrush, watercolour and the rest) go into the saved PDF
as a 200 dpi picture of the stroke, so other apps show them as Sheaf does; Sheaf itself keeps them editable. Sheaf 1.2
opens files with the new brushes: 1.2.4 and later draw them as Preview does; 1.2.3 and older draw each as the nearest
of their nine pens (a charcoal line as crayon), keeping its thick and thin. **Brush Studio** (the sliders button in a
pen's settings) has every setting of a brush, grouped (stroke, taper, speed and pressure, grain, edge), with a pad
beside them to draw on (above them on a phone, a small window or with large text); changing a built-in brush makes
your own copy of it, which the library lists with the others (the built-in one stays, and Reset goes back to it). A
pen's settings also have any colour, through + and the colour picker; colours picked that way are kept for every pen.
On a phone the top bar keeps the most used buttons, and the dock shows the chosen pen with a button that opens the
whole case. Whenever the top bar is too narrow for its buttons (a narrow window, large text) the ones that don't fit
move into More. On Android, menus are made for fingers: rows 44 high, and a submenu slides in place of its menu with
Back at its top (Android's Back goes back a level too); on Windows submenus open beside their menu. Menus and
popovers rise into place and sink away when closed. In the strip, the chosen option (Pointer, Lasso, Points, Hand;
Precise, Whole Strokes) is marked by a pill that slides to the next choice, and can be dragged across the options
and let go on the one you want. The page strip and the Style
panel can be made wider by dragging their inner edge, and keep that width. With the Text tool, a tap away from the
box you are typing in finishes it; the next tap starts a new one. Crayon is wax on paper: solid with flecks of paper
showing through and a broken edge, the same whichever way the stroke runs. The dock, its strip and the floating bars
are frosted glass: the page shows through them blurred, its colours lifted. The page strip and the Style panel float
over the page as frosted cards, and the page fits in the room between them. The top bar is three frosted pills
floating over the page (back and the document's name, the page, and the document's tools with Save), with the
window's own buttons in a pill of their own on Windows; the gaps between them still drag the window. Over the page
the pointer shows the tool in hand: a dot for a pen, a ring for the eraser, a cross for shapes and lines, the text
cursor for text, a hand for moving the page. Popovers and menus over the page are frosted too. In the strip, the
chosen option moves as Apple's segmented controls do: its leading end goes first and the pill gathers as it lands,
it swells when held, follows the finger with rubber-band ends, and lights the option it will land on. In a text box,
bold, italic, underline and colour (from the Style panel, or Ctrl+B, I and U) style the chosen words, or what is typed
next when nothing is chosen, and show while typing; new text takes the style of the text it follows. The precise
eraser has three sizes in its strip, and the pointer's ring shows how wide it rubs at the page's zoom. The page strip
and the Style panel slide in from their sides and back out.

Sheaf Preview has a new look, "Atelier": gallery white by day and charcoal by night, one brass accent, titles in
Instrument Serif, continuous (Apple-style) corners, frosted glass, and motion that follows the finger and settles
softly. Home shows notebooks as matte boards in artists' pigments (lamp black, ultramarine, burnt sienna, terre verte,
bone, yellow ochre and others), their titles in italic, standing on a frosted ledge, with shelves as rows of spines and
recent files as cards showing their first page. On a wide screen a frosted sidebar goes between Home, every notebook
(from every shelf), Recent and each shelf, and search finds notebooks and files by name. On a phone the title is large,
three covers stand on each ledge, and Open and New float in a glass pill at the bottom. A notebook opens
by its cover growing to fill the window as the page comes in, and closing it puts it back on the shelf. Dialogs and
sheets (New Notebook, which shows the cover as it will look, questions, Settings) come up as frosted glass over a
blurred screen; on a phone they come from the bottom and can be pulled down to close. The first time Sheaf opens with
nothing in it, a welcome says what it is. It has its own app icon (three sheets bound by a brass band) and, on
Android, a splash screen.

It behaves as each platform does. On Windows: right-click the page or anything on it for a menu at the pointer (cut,
copy, paste, duplicate, turn, style, delete; or paste, add or duplicate a page, paper, fit width), with the keyboard
shortcuts shown; switches look like Windows 11's; covers lift under the pointer; Sheaf's own title bar keeps snapping
and snap layouts. On Android and other touch screens: hold a finger on the page (where it wouldn't be writing: once
a pen has been used, or with Select, Lasso or Hand) for the same menus, made for fingers, with a tick felt in the
hand; switches look like Android's; Back closes what is open. A switch flips on a tap or a deliberate drag across
it, and a scroll that starts on one scrolls the page. On Home, press and hold a notebook's cover (or drag it with
the mouse) to pick it up and drop it on a shelf, a folder or the bar of places that rises; its menu is the three
dots beside its name. On a phone the pen's settings and the brush library are sheets made for a thumb, from the foot
of the screen. The selection, its handles and the lasso
are in the accent. Going to a page from the strip, or to a page just added, glides there; the page strip can be
flung and settles at its ends, and it glides along to show the page in view. When the window is too narrow for the page strip and the Style panel beside the page
(a tablet held upright, a narrow window), the strip steps aside for the Style panel and comes back when there is
room. Motion follows the system's "Animation effects" (Windows) or "Remove animations" (Android) setting.

Sheaf Preview arranges as Sheaf does. Whatever is chosen has a round handle above it: drag it to turn the choice to
any angle, Shift for 15° steps; near a right angle it settles onto it, and a small label shows the angle as it turns.
Handles on the box's corners resize, and on its sides stretch one way (Shift keeps the shape at a corner); several
objects resize together, each from its place in the box, turned shapes keeping their turn and text growing with them.
**Arrange** in the selection bar and in the right-click or long-press menu brings forward or to the front, sends
backward or to the back, aligns edges and middles (one object against its page), spaces three or more evenly across
or down, groups and ungroups, locks and hides (Ctrl+G, Ctrl+Shift+G, Ctrl+] and Ctrl+[, with Shift to the front or
back). **Layers** in the top bar (in More on a phone) opens a card with the page's layers, the top first, groups with
their members under them: tap one to choose it, its eye hides or shows it, its padlock locks it, and drag it up or down
(the others slide aside; let go among a group's members, it joins the group). Double-click or double-tap a layer to
name it, and fold a group away with the arrow beside it. The card's **History** tab lists every
step by name; tap one to go back or forward to it. The **Zoom** tool (Z, beside Hand) zooms in a step with a click,
out with Alt or the right button, and smoothly by dragging right or left. With Vertex Select, the right-click or
long-press menu adds a point where it was asked for on the outline, makes points smooth or corners, deletes them, and
closes or opens the path (at the point picked).

Sheaf Preview's notebooks work as Sheaf's do. After the last page lies the next sheet: tap it or start writing on it
and it becomes a page, like the one before. In the page strip, drag a page with the mouse, or hold it a moment with a
finger or pen, to pick it up: it follows the hand, the other pages step aside, and it settles into its new place.
Right-click a page there (or hold it and let go) for its menu: turn it, duplicate it, add a blank page after it, move
it up or down, start or rename a section, change its paper, or delete it. Sections show as brass tabs on their first
page in the strip, the page pill at the top shows the section you're in, and pressing the pill lists the sections to
go to. **Tidy Handwriting** in the selection bar (and the right-click or long-press menu) tidies the chosen writing,
which glides to its place. The **ruler**, **protractor** and **compass** are in the Shapes menu, More and the page's
menu: move one by its body (throw it and it glides, then settles where its knobs are clear of the panels), turn it by its knob or with two fingers (it settles on a whole
degree, and onto 0°, 45° or 90° when near), and write along it with the pen: along the ruler's edge, out from the
protractor's centre at whole degrees, round its rim, or round the compass (a pen on the compass's pencil draws with
it). The length, angle or radius shows by the pen as you go; right-click or hold the instrument for Set Angle, Make
Level, Set Radius and putting it away. On Home, **Add a PDF** (or dropping PDFs on Home) makes notebooks of PDFs you
have, **Show All** lists every notebook from every shelf, **Select** chooses several notebooks to move to a shelf or
delete, and a notebook can be carried onto a shelf: drag its cover with the mouse, or hold it and move with a finger.
While a cover is carried, a frosted bar at the bottom offers **Off the Shelf**, the folder above, and every shelf, so
it can be taken out of a shelf from anywhere on the page. Home shows two rows of covers, with **Show More** under them
for the rest. **New** in the top bar drops a menu: **New Notebook**, **New PDF** (one blank page in A4, Letter, Legal,
A3 or A5, the usual size where you live first; Save asks where the first time, and closing with changes asks first)
and **New Image**. Inside a shelf, **New Notebook** makes one there (New's New Notebook does too), and **New Folder**
groups notebooks further, as deep as you like; a shelf's folders open like shelves, and **Move To** lists every shelf
and folder.

Sheaf Preview's text boxes take styled words as Sheaf's do. **Superscript** and **Subscript** in the Style panel (or
Ctrl+Shift+= and Ctrl+=) raise or lower the chosen words, or the whole box when it is chosen and not being typed in.
**Symbol** opens the symbols beside the panel, the last you used at the top, and typing carries on while they are open;
**Equation** types an equation the quick way with a live preview, fractions stacked as the page will show them. Both
are in a text box's right-click or long-press menu too. Home's **Open** opens PNG and JPEG pictures as well as PDFs,
and **New Image** (by Recent) starts a blank one at a common size or any size, on white, see-through or a colour. A
picture you opened is never saved over: Save asks where the first time (PNG or JPEG), then saves there, and closing
with changes asks first. More → **Export** saves an image as PNG, JPEG or PDF, and a PDF's or notebook's pages as PNG
or JPEG pictures (several pages go into a folder you pick, numbered).

Sheaf Preview's dock has three modes, chosen with the button at its left: **Edit**, **Comment** and **Fill & Sign**,
each with its own tools. In Comment, **Highlight**, **Underline** and **Strike** (one button, the three in the strip
above it) follow a PDF's words as you drag, line by line, or mark the box you drag where there are no words, as on
handwriting; **Note** puts a sticky note where you tap and opens it to write in. Double-tap a note or a mark (or choose
it and press Comment) to write its comment, and tap Note again, or the Comments tab of the Layers card, to list every
note and mark of the document. Notes and comments are saved as real PDF comments, so other readers list them too. In
Fill & Sign the form's fields show tinted: tap a check box to tick it, an option button to choose it, a text field to
type in it where it is (Tab goes to the next field; the Date tool puts today's date in it), a choice to pick from its
options, or open **Fields** for every field in a list. **Signature** asks for your signature the first time (draw it,
type your name in black or blue, or choose a photo of it, whose paper is made see-through so it sits on the line like
ink), keeps it on this device only, and puts it wherever you tap; **Text**, **Date** and **Tick** or **Cross** fill in
forms that have no fields. Values go into the PDF's own form, so other readers show them. Once a pen has been used
fingers only scroll, but a finger's tap still fills a field and puts down a note, a signature, the date, a tick or a
text box. In Edit, a highlighter begun on a PDF's words highlights them line by line, as the Highlight tool does.

Word, Excel and PowerPoint conversions work without Office: Sheaf has its own converters and uses them unless you
choose otherwise. When Microsoft Office or LibreOffice is installed, each conversion tool can use it instead, for an
exact copy of the layout and for older .doc, .xls and .ppt files. PDF to OneNote needs the OneNote desktop app (free
from Microsoft); other versions of OneNote can't receive pages from other apps, but take a PDF through Insert › File
Printout. OCR reads the languages installed in Windows with "Optical character recognition" (Settings › Time &
language › Language).

## Using it

- Drop files anywhere in the window: PDFs open in their own tabs, images and Office files go to the tool that converts
  them. Images dropped on an open document are placed on the page in view.
- Recent files on Home: the arrows page through older ones. Hover a file and press its ×, select it and press Delete,
  or right-click for Remove and Clear All. This only forgets the file; it stays on disk.
- Open a PDF with Sheaf from Explorer ("Open with"). A second launch hands its file to the open window.
- Batch tools save next to the originals with a suffix (`report-compressed.pdf`) and never replace a file. Choose one
  folder for everything in Settings.

| Keys | Does |
| --- | --- |
| Ctrl+T, Ctrl+W, Ctrl+Shift+T | Home, close tab, reopen the tab closed last |
| Ctrl+Tab, Ctrl+] and Ctrl+[, Ctrl+1 … 9 | Next tab, next and previous tab, go to tab |
| Ctrl+O, Ctrl+S, Ctrl+Shift+S | Open, save, save as |
| Ctrl+Z, Ctrl+Y | Undo, redo |
| V, Q, D, H, Z, E | Select, lasso, vertex select, hand, zoom, eraser |
| 1 … 5 | The five kept pens |
| Ctrl+F, Enter or F3, Shift+Enter or Shift+F3 | Find text and handwriting, next, previous |
| T, R, O, Y, L, A, C, P, B, I, X | Text, rectangle, ellipse, triangle, line, arrow, curve, pen, path pen, image, lift (Edit) |
| M, U, K, N | Highlight, underline, strike through, note (Comment) |
| S, D, X, C | Signature, date, tick, cross (Fill & Sign) |
| Ctrl+G, Ctrl+Shift+G | Group, ungroup |
| Space (held) or middle button | Pan |
| Ctrl+wheel, Ctrl+plus/minus, Ctrl+0 | Zoom (the wheel zooms towards the pointer), fit width (or type a zoom in the box at the bottom) |
| Delete, arrows, Shift+arrows | Delete, nudge 1 or 10 pt |
| Ctrl+D, Ctrl+X, Ctrl+C, Ctrl+V | Duplicate, cut, copy, paste |
| Ctrl+B, Ctrl+I, Ctrl+U (while typing) | Bold, italic, underline the words picked |
| Ctrl+Shift+=, Ctrl+= (while typing) | Superscript, subscript |
| F2 (in the layers) | Rename the layer or group |
| Enter, with a tool chosen | Place what it makes in the middle of the view |
| Space (Scan) | Capture a page with the camera |

## What Sheaf changes on your PC

- Its own folder, `%LOCALAPPDATA%\Sheaf`: `settings.json`, `history.json` (Recent files), `signature.json` (your
  saved signature, which never leaves the PC), `colors.json` (recent colours), `activity.log`, copies of its fonts,
  and copies of fonts you add.
- An open document works on a private copy in `%TEMP%\Sheaf\work`, removed when its tab closes (and copies left by a
  crash after a day). Saving writes the file only when you choose Save.
- The camera is only switched on when you press **Start Camera** in Scan, and off again when you switch to Scanner or
  Photos or close the Scan tab. Frames never leave the PC.
- Conversions with Microsoft Office start Word, Excel or PowerPoint in the background and close them when done. If
  Office stops to ask a question or takes longer than two minutes a file, Sheaf stops the copy of Office *it* started,
  shows the question it asked, and leaves any Office window you had open alone.
- For those conversions Sheaf also changes Office's own settings in the registry, and only these: during PDF to Word
  with Word it turns off Word's "Word will now convert your PDF" question (a hidden Word can't show it, so it would
  wait for ever) and puts your setting back afterwards; and it clears Office's crash notes for the files it converts
  and for a copy of Office it had to stop, so Office doesn't refuse those files later.
- PDF to OneNote adds a new page to OneNote's Quick Notes, only when you press **Send to OneNote**.

Apart from those Office settings, nothing is written to the registry, and nothing runs at startup.

## Building from source

Needs the .NET 10 SDK on Windows.

```bash
dotnet build
```

```bash
dotnet run --project src/Sheaf
```

```bash
dotnet test
```

Publish one self-contained exe to `src/Sheaf/bin/publish/` (64-bit Intel and AMD):

```bash
dotnet publish src/Sheaf/Sheaf.csproj -p:PublishProfile=FolderProfile
```

For 32-bit Windows or Windows on ARM, name the runtime and a folder of its own (`win-x86` or `win-arm64`):

```bash
dotnet publish src/Sheaf/Sheaf.csproj -p:PublishProfile=FolderProfile -p:RuntimeIdentifier=win-arm64 -p:PublishDir=bin/publish/win-arm64/
```

Sheaf Preview (Avalonia) for Windows, and for Android (needs the .NET Android workload and the Android SDK):

```bash
dotnet run --project src/Sheaf.Desktop -- --sandbox sandbox/run
```

```bash
dotnet publish src/Sheaf.Desktop/Sheaf.Desktop.csproj -p:PublishProfile=FolderProfile
```

```bash
dotnet publish src/Sheaf.Android/Sheaf.Android.csproj -c Release -f net10.0-android
```

The Android release build is trimmed and compiled ahead of time, so it takes several minutes. Without your own
signing key it is signed with the .NET debug key.

**Sandbox mode** keeps the settings, history, signature, work files and log of a test run in one folder:

```bash
dotnet run --project src/Sheaf -- --sandbox sandbox/run
```

Other command-line options: `Sheaf.exe [files…] [--tool <id>]`, for example `--tool merge a.pdf b.pdf` or
`--tool redact contract.pdf`.

### Project layout

| Folder | What's there |
| --- | --- |
| `src/Sheaf.Core/Editing` | The document model (pages and the objects added to them), shape geometry and pens (`ShapeGeometry`), paths and their points (`PathEditing`), text with styled words, scripts and fractions (`TextLayout`), quick equation typing (`MathText`), recognising held strokes (`ShapeRecognizer`), pictures (`ImageLook`), opening and saving with the editable layer, paper rulings (`PaperPattern`), form fields, finding text and codes, redaction |
| `src/Sheaf.Core/Notes` | Notebooks (cover, last page and sections stored in the PDF) and reading handwriting with Windows' recogniser |
| `src/Sheaf.Core/Scanning`, `Ocr` | Page edges, straightening and filters; writing scans; OCR and the invisible text layer |
| `src/Sheaf.Core/Pdf`, `Rendering`, `Office` | Page operations, taking text out for redaction (`TextRemover`), stamping, compression, encryption, pictures with Skia (`Pictures`), Office conversion (`Office/BuiltIn`: Sheaf's own Word, Excel, PowerPoint and PDF to Word converters), OneNote |
| `src/Sheaf.Core/Services` | What each platform does its own way: drawing PDF pages, OCR, handwriting, system fonts (`PlatformServices`); the Windows versions are in `Services/Windows` |
| `src/Sheaf.Shared` | What the apps share apart from their screens: settings, history, the notebook library, undo (`EditHistory`), page operations, saving and autosave, handwriting work, finding, editor geometry, what the Style panel offers (`Editing/StyleChoices`), the Path Pen, Vertex Select, curve points and hold to snap (`Editing/VectorEditing`), arranging (align, order, groups, turning, the Layers and History lists: `Editing/Arranging`), the Skia page painter (`Drawing/PageDrawing`), and the design values (1.2's palette, Sheaf Preview's `Design/Atelier` colours, type, spacing and corners, motion springs and gestures, continuous corners, colour maths, icons, easing, shelf layout) |
| `src/Sheaf.UI` | Sheaf Preview's screens in Avalonia, for Windows and Android: Home, the editor (`Editor/PageCanvas`), the Style panel (`Editor/StylePanel`), the Layers and History card (`Editor/LayersPanel`), settings; the theme and the motion layer (`Theme`, `Motion`), and its own controls (`Controls`: surfaces with continuous corners, the slider, platform-style switches, notebook covers and the ledge, the window's buttons); dialogs and sheets share `Views/Sheet` |
| `src/Sheaf.Desktop`, `src/Sheaf.Android` | The two Sheaf Preview apps around `Sheaf.UI` (Android's PDF renderer and "Open with" are in `Sheaf.Android`) |
| `src/Sheaf/Shell` | The window: custom title bar with tabs |
| `src/Sheaf/Pages` | Home, Settings, batch tool tabs; `Document` (the editor: canvas, tool rail, style bar, pen tray, layers, page strip, panels) and `Scan` |
| `src/Sheaf/Tools` | One class per batch tool; `ToolCatalog` lists them all |
| `src/Sheaf/Ui` | `Theme` (every colour and size), fonts, icons, motion, and the controls in `Ui/Controls` |
| `src/Sheaf/Platform` | Single instance, scanner, Recycle Bin, Windows calls (settings and history are in `Sheaf.Shared`) |
| `tests/Sheaf.Core.Tests` | Engine tests; they render pages to check that what Sheaf draws lands where a reader sees it, and cover shapes, paths, pens, erasing, cropping, styled text, recognition and redaction |
| `tools/make-icon.ps1` | Draws the app icon, the same mark as the title bar |

### Adding a tool

1. Write the operation in `Sheaf.Core`, with a test.
2. Add a class in `src/Sheaf/Tools` that derives from `Tool`: give it a `ToolInfo` (id, title, one-line summary,
   category, icon, accepted files, button text), build its options in `BuildOptions`, check them in `Validate`, and
   do the work in `RunAsync`, usually through `run.EachFileAsync`, saving with `run.Output.FileFor(...)`.
3. Add it to `ToolCatalog` (a factory, and its place in `Order`).

The file list, primary button, progress, cancel, result line and Recent files come with the shared tool tab.

## Known limits

- Sheaf adds to pages; it doesn't rewrite text that is already in a PDF. To replace a word, redact it or cover it
  with a white box and type over it.
- Signatures are pictures of a signature, like signing a printout; they are not certificate-based digital signatures.
- Text redaction needs to follow the page's fonts: when a page draws its text in a way it can't follow (a font
  without widths, text inside a form object, or a picture under the words), that page is redrawn as an image instead,
  as area marks always are, with an OCR text layer when Windows can read the language.
- Filled text fields get their appearance from PDFsharp and some viewers redraw them in their own style.
- The camera and scanner paths use Windows' own APIs
- The built-in converters cover the common parts of a file: Word headers, footers and text boxes, Excel charts and
  pictures, and PowerPoint charts, SmartArt and effects are left out, and .doc, .xls and .ppt files need saving in
  the newer format first. Built-in PDF to Word gives flowing paragraphs, not columns or tables. Choose Office or
  LibreOffice in the tool when they are installed and the layout matters.
- PDF to OneNote was written against OneNote's documented interface but not tried on a PC with OneNote installed;
  report what happens.
- Protect PDF uses AES-128: AES-256 PDFs don't open in Windows' built-in PDF engine or in older readers.
- Dashed and dotted lines are set in Sheaf Preview. Sheaf 1.2 draws them and keeps them, but has no setting for
  them yet.
- Paths don't take line ends: turning a line or an arrow into a path (by adding a point, pulling out handles or
  closing it) drops its arrowheads.
- Page colour and ruling apply to blank pages; pages from a PDF keep their own paper.
- Handwriting search needs a handwriting recogniser for your language in Windows (Settings › Time & language ›
  Language: the language's options). Words are read a few seconds after you stop writing.
- Pen-only drawing, palm rejection and the pen's eraser end and side button need a pen and a touch screen, and tablet
  pressure through Wintab needs a tablet driver; they were built to Windows' pen and touch input and to the Wintab
  interface but tested here with a mouse only.
- Tidying straightens and evens handwriting; it doesn't redraw letters in a new hand.
- Sheaf Preview for Android: Previews 4 and 5 ran on one real phone (a Redmi Note 12). Preview 5 was much better
  there than 4, but writing in a document and the pen's menus still lagged. Preview 6's work on those was measured
  on a Windows PC and on an Android 14 emulator, which runs on the PC's processor and graphics card; it has not been
  run on a real phone or tablet, so its speed there, whether it reaches 120 Hz, pen pressure, palm rejection with a
  real hand and a mouse on an Android tablet are untested. On a phone the editor's other menus (Select, Eraser,
  Mode, All Pens) still open as popovers, which take a moment longer than the pen's sheet.
- In Sheaf Preview, the new pens and brushes were tried with a mouse and with the test tool's simulated pen, not with a
  real pen, a finger or on a real Android device. The sliding menus and Brush Studio's phone layout were tried on the
  emulators, not on a real phone or tablet. Windows touch screens get the PC menus (submenus beside), and a finger
  held on the page gives the PC context menu there. The glass is
  frosted even with Windows' "Transparency effects" off. On Windows, menus and popovers open inside the window (so
  they can be frosted), and can't reach past its edge.
- Sheaf 1.2.3 and older, saving a file that has drawings made with Sheaf Preview's new brushes, keep the drawings but
  turn them into the nearest of their own pens for good.
- Sheaf Preview's Layers card closes when the page is touched (as a painting app's layers popover does), and lists
  one page at a time; choosing several layers there at once (Ctrl or Shift) isn't in it yet.
- Sheaf Preview's page strip drag, carrying notebooks onto shelves and the ruler's two-finger turn were tried with
  the test tool's simulated mouse, pen and fingers on Windows and Android emulators, not with a real hand. Tidying
  reads the words of the handwriting on Windows only; on Android it tidies by the writing's shape alone. The page
  strip moves one page at a time (several at once comes with Pages mode).
- Sheaf Preview's long-press menus, haptic tick and splash screen were tried on Android emulators, and its Windows
  touch behaviour with the test tool's simulated finger, not on real touch hardware.
- Sheaf Preview's own title bar on Windows was checked with Windows' hit-testing (which parts drag, which are
  buttons, minimise, maximise and close), not yet by dragging and snapping with a real mouse.
- While you type in a text box, a fraction shows as a raised top and a lowered bottom; it stacks on the page once you
  finish typing.
- On Android, symbols and equations are written in Roboto (Android has no Segoe UI Symbol). Signs Roboto lacks (some
  set, logic and arrow signs) show on screen from Android's symbol fonts but are missing from a PDF saved on Android.
  The equation sheet, Export and Android's own file pickers (saving a picture, opening one) were tried on the phone
  emulator, not on a real device.
- Folders inside shelves are Sheaf Preview's. Sheaf 1.2 lists the notebooks in them in its All Notebooks tab, but
  its Home shows a shelf's own notebooks only, not its folders.
- Sheaf Preview doesn't save an image document by itself (it asks where, the first time): on Android, a picture with
  changes not yet saved is lost if Android closes the app in the background.
- Comments from other PDF apps (an Acrobat highlight, say) show on the page on Windows (Android's PDF engine leaves
  them out) but aren't in Sheaf's Comments list and can't be changed in Sheaf. Android's PDF engine draws no form
  fields, so there Sheaf draws what they hold, and every check box and option button (in a plain look of its own,
  not the form's). A form whose ticked box has no look of its own gets a tick drawn in it when saved. Comment and
  Fill & Sign were tried with the test tool's simulated mouse, pen and fingers, not a real hand; option buttons with a
  form made for the test.

## Where files live and uninstalling

Delete the folder you unzipped Sheaf into, and `%LOCALAPPDATA%\Sheaf`. Files you made with Sheaf stay where they
were saved.

## License

Sheaf is free software: you can redistribute it and/or modify it under the terms of the
[GNU Affero General Public License](LICENSE) as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. It is distributed in the hope that it will be useful, but without any
warranty; see the license for details. Earlier releases came out under the MIT License, and copies of those stay under
it.

Third-party parts, with their licences shipped in the `Licenses` folder next to `Sheaf.exe`
(see [THIRD-PARTY-NOTICES](src/Sheaf.Core/Assets/Licenses/THIRD-PARTY-NOTICES.txt)):

- **Geist** and **Geist Mono** by the Geist Project Authors, **Sacramento** by Astigmatic, and **Instrument Serif**
  by the Instrument Serif Project Authors (Sheaf Preview's titles), under the SIL Open Font License 1.1. The embedded Geist copies carry a "Sheaf " prefix in their internal names so an installed Geist
  is never used instead; Sacramento is unmodified.
- **PDFsharp** 6.2.4 (empira Software GmbH), MIT License. Versions 6.5.0 and later are AGPL-3.0; the package stays
  pinned at 6.2.4 for now.
- **MigraDoc** 6.2.4 (empira Software GmbH, page layout for the built-in Word and Excel converters) and the
  **Open XML SDK** 3.5.1 (.NET Foundation, reading and writing Office files), MIT License.
- **PdfPig** (text positions, for finding and marking text and for PDF to Word), Apache License 2.0.
- **ZXing.Net** (QR codes and barcodes), Apache License 2.0.
- Pages are drawn, pictures decoded, text recognised and cameras and scanners reached through components built into
  Windows.

Made by [agenth1tman](https://github.com/agenth1tman)
