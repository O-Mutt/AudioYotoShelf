# Spec: chapter icons

**Status:** Implemented (issues #248, #252, #253)
**Scope:** how a transfer finds the 16×16 icon for each chapter, what each lookup costs, and what
happens when Gemini cannot be used.

## 1. Problem

Every chapter icon was a Gemini image call, about $0.067 each on `gemini-3.1-flash-image` (the image
is returned at about 1K resolution and shrunk to 16×16). A 40-chapter book cost about $2.70. Three
things made that worse than it had to be:

- "Chapter 7" says nothing an icon could show, yet each numbered chapter got its own image.
- Icons were saved once, after the last chapter. A transfer that stalled or restarted halfway lost
  every icon it had already paid for, and the retry paid again.
- The only limit was a request count. `RateLimitedIconService.DailyLimit` (490 a day) is the free
  tier's request cap, not a spend cap: on a paid key it allows about $33 a day. A Gemini project's
  own monthly spend cap is what stops spending, and when it is hit every call fails with a 429.

## 2. Lookup order

For each chapter, `IconLookup` (used by `TransferOrchestrator.GenerateIconsAsync`) takes the first of
these that gives an icon:

1. **An icon already made for the same prompt**, in this run or stored from an earlier transfer by
   the same user (`GeneratedIcon.ContentHash`). Costs nothing.
2. **A good match in Yoto's public icon library.** Costs nothing, and nothing is uploaded: the
   public icon's own media id is used as `yoto:#{mediaId}`.
3. **A Gemini image**, uploaded to the user's Yoto account.
4. **When Gemini cannot be used** (section 5): the nearest public icon, however loose, then the
   book's own icon, then no icon.

Each icon is saved as soon as it is found, so a transfer that stops keeps what it has made. A failed
save is an error, not a chapter without an icon, and a cancelled transfer stops at once.

A playlist send (`PlaylistTransferOrchestrator`) asks `IconLookup` for one icon per book, with the same
book prompt (`BuildBookIconPrompt`) and the same four steps. A book sent alone and in a playlist therefore
shares one stored icon, a second send of the same playlist makes no Gemini call, and a book over the
daily limit falls back as in section 5 without failing the send. Gemini stops for the rest of a card once
section 5 applies, as in a single-book transfer.

## 3. Numbered chapters share one icon

`ChapterIconTitles.IsGeneric` is true for a title that only numbers or labels a track: blank, a bare
number in digits or words, "Opening Credits", "End Credits", "Closing Credits", "Credits", or a title made only of label
words (chapter, track, part, disc, section, book, act, and the like), numbers (digits, number words,
roman numerals) and "of". Roman numerals and single letters count only beside a label word, so "Mix"
and "Civil" are titles. The label words include the chapter and part words of German, French, Spanish,
Italian, Dutch and Russian. Letters of any script count as letters, so "Дракон" is a title. An audio file
extension is ignored, because a file with no Audiobookshelf chapter is titled by its file name.

| Generic | Not generic |
| --- | --- |
| `Chapter 7`, `Chapter IV`, `Part II`, `Track 03` | `Chapter 7: The Dragon's Lair` |
| `Disc 1 - 03`, `Chapter 7 of 40`, `Chapter Twenty-One` | `Part of Your World`, `Book of Shadows` |
| `03`, `One`, `Track 03.mp3`, `Kapitel 7`, `Opening Credits`, an empty title | `Prologue`, `Introduction`, `Track 3 - Intro` |

A track titled with the book's own name and a number is judged by the number. `IsGeneric` is given
the book title, and removes its words from the start or the end of the track title, but only when they
stand there whole and in order. For "The Hobbit", `The Hobbit - 01`, `01 - The Hobbit` and
`The Hobbit - Chapter 3` are generic; `The Hobbit - Riddles in the Dark` is not, and neither are
`The Hobbits - 01` or `Return of The Hobbit 3`. A track titled with the book's name alone is
generic too: a one-track book is titled after itself, so it takes the same icon a playlist stores for that
book. A book with no title removes nothing.

A generic chapter takes the **book's icon**. It is asked for from the book title and genre alone
(`BuildBookIconPrompt`), so every generic chapter of a book hashes to the same stored icon. A book
whose chapters are all "Chapter 1" to "Chapter 40" makes at most one Gemini call, and a repeat transfer
makes none. A chapter with a real title still gets its own icon.

Single-file books are a special case: with no chapters, the one track is titled after the book, so it
is a real title and gets one icon.

## 4. Public library matching

`PublicIconCatalog` fetches
[`GET /media/displayIcons/user/yoto`](https://yoto.dev/api/icons/getPublicIcons) once and keeps the list in
the shared cache for 24 hours (key `yoto:public_icons`). An unreadable library is logged and treated as empty; it never
fails a transfer.

`PublicIconMatcher` scores each icon against the chapter's keywords: the title's words, lower-cased,
without stop words, label words, numbers or words under three letters, and with a plural folded into its
singular. A keyword found in the icon's **title** scores 2 when the keywords found there make up at least
half of the icon's own title words, and 1 when they are a passing mention in a longer name. One found only
in its **tags** scores 1.

- **Strict**, used in place of generating: score of at least 2 **and** the icon must cover at least half
  of the title's keywords. "The Dragon's Lair" (dragon, lair) takes an icon called "Dragon"; "Mr Dursley's
  Bad Day" (dursley, bad, day) does not take one called "Day". A single tag hit alone is not enough,
  and neither is one word of a long name: "The Open Road" does not take "Rocky Road - Bag of Marshmallows".
- **Relaxed**, used only when Gemini cannot be used: any keyword hit.

The best score wins; among equals, the icon with the shorter title. An icon whose media id is not
exactly 43 characters is never offered, because Yoto rejects the whole card for a malformed icon id.

A strict match is stored as a `GeneratedIcon` with `Source = YotoPublicLibrary`, the public icon's id
in `PublicIconId`, and the hash of the prompt that would have been sent to Gemini, so a repeat transfer
reuses it without asking the library again. The transfer's track list reports each chapter's
`IconSource` (section 8).

## 5. When Gemini cannot be used

Generation stops for the rest of the run when the daily request cap is reached
(`IconQuotaExceededException`) or after three failed Gemini or upload calls in a row, for example a
project over its spend cap or an outage. Without it, a long book would cost one slow failing request per
chapter. A success resets the count.

From then on each chapter that has no icon takes, in order: the nearest public icon (relaxed match),
then the book's own icon if this run or an earlier transfer made one, then no icon. A loose public match
is stored **without** a hash, so the next transfer, with Gemini working, still makes the proper icon.
Until generation stops, a loose match covers only the chapter whose call failed: the next numbered chapter
asks Gemini for the book's icon again.

## 6. What it costs

- Price: about $0.067 per generated icon on `gemini-3.1-flash-image` (secondary sources; check
  [Google's pricing](https://ai.google.dev/pricing)).
- A numbered book: about one icon. A book of named chapters: one per chapter that has no good public
  match. A repeat transfer: none.
- `RateLimitedIconService.DailyLimit` bounds requests per day, not money. Set a monthly spend cap on the
  Gemini project to bound money.
- Icons made before this change were stored under a per-chapter prompt, so a numbered book transferred
  again pays for one book icon once.

## 7. Not covered

- The model and image size are unchanged.
- No signed-in call to `/media/displayIcons/user/yoto` has been made from this repository, and no card with
  a public icon has been tried (issue #250). The path, the `displayIcons` wrapper and the
  `yoto:#{mediaId}` form come from Yoto's documentation. If the call fails, transfers generate as before.

## 8. Where the app shows icons

The transfer's track list (`TrackMappingResponse`) returns `IconUrl` and `IconSource` for each track.
`IconSource` is the stored `IconSource` name, except two values worked out from the stored row, with no
new column (`TrackIcons.SourceOf`):

| Value | Stored row |
| --- | --- |
| `YotoLibraryLoose` | `Source = YotoPublicLibrary` and `ContentHash` is null: the loose match of section 5 |
| `BookIcon` | `ContextTitle` equals the transfer's book title, not "book - chapter" |

The loose match is checked first, because a numbered chapter's loose match also has the book title. A book
title changed after the transfer makes its book icon show as its stored source. A track with no icon has a
null `IconSource`.

The track list also returns `IconId`, the stored icon's id. `IconUrl` can be null for an icon that exists:
Yoto's upload answer can carry `"url": {}`, so `GeneratedIcon.YotoIconUrl` is null while `YotoMediaId` is set,
and a reused icon keeps the null. Whether a track has an icon therefore comes from `IconSource`, which is null
only when the track has no `GeneratedIcon`, never from `IconUrl`.

The Transfers page lists each track with its icon, 24 px, scaled up from 16 px with nearest-neighbour as
the Cards page does, and the source as text ("Icon: Generated", "Icon: Yoto library", "Icon: Book icon",
"Icon: Cover", "Icon: Uploaded", "Icon: Closest Yoto library icon"). A track whose icon has no URL, or whose
URL does not load, shows a dashed empty box and the source with "(no preview)", for example
"Icon: Generated (no preview)". A track with no icon (`IconSource` null) shows the box and "No icon"
("No icon yet" while the transfer runs, because icons are made after the upload).

- **One shared icon.** Two or more tracks with the same `IconId` show "N tracks share one icon." under the
  track toggle. The book page shows the same line for its last transfer, from the `Icons` counts
  (`TracksWithIcon`, `DistinctIcons`) of `existingTransfer`, which count `GeneratedIconId`. Skipped tracks
  are not counted.
- **Gemini did not make an icon.** A completed transfer with tracks that have no icon (`IconSource` null), or
  only a loose match whether or not it has a URL, says "Gemini did not make an icon for N tracks", with how
  many of each. It does not say why: a missing Gemini key, the daily limit and failed calls leave the same
  rows, so the page cannot tell them apart.
