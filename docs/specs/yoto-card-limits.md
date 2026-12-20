# Spec: Yoto MYO card limits

**Status:** Implemented ([#113](https://github.com/O-Mutt/AudioYotoShelf/issues/113),
[#117](https://github.com/O-Mutt/AudioYotoShelf/issues/117),
[#121](https://github.com/O-Mutt/AudioYotoShelf/issues/121),
[#232](https://github.com/O-Mutt/AudioYotoShelf/issues/232))
**Scope:** the limits `CardCapacityCalculator` checks before building a Make Your Own (MYO) card,
and why they differ from Yoto's published numbers.

## 1. Published limits

Yoto's support article ([How much audio fits on a Make Your Own card?](https://support.yotoplay.com/en_gb/how-much-audio-fits-on-a-make-your-own-card-r1ssdFimfl),
updated 2026-07-20) lists, per card:

- 100 tracks
- 100 MB / 60 minutes for any single track
- 500 MB / 5 hours total

Yoto's [Make Your Own page](https://yotoplay.com/myo) lists the track, per-track and 500 MB limits
but no 5-hour figure.

## 2. Observed behaviour

Measured on 2026-11-24 from cards this app built. Durations and sizes are the values Yoto
returned after transcoding (`TrackMappings.TranscodedDuration` / `TranscodedFileSize`).

| Book | Duration | Tracks | Uploaded (source) | Stored by Yoto (opus) | Bitrate |
|---|---|---|---|---|---|
| Prisoner of Azkaban | 11.54 h | 24 | 629.5 MB | 476.4 MB | ~96 kbps |
| Chamber of Secrets | 9.62 h | 20 | 524.2 MB | 342.8 MB | ~83 kbps |
| Chamber of Secrets (another edition) | 6.53 h | 12 | — | 204.8 MB | ~73 kbps |
| Goblet of Fire (5.1 AAC, 729 kbps source) | 20.23 h | 39 | 6,343 MB (tracks up to 265 MB) | **566.1 MB** | ~65 kbps |

All four cards were accepted. The first three play end to end; Goblet of Fire playback is still to
be checked. So:

- **The 5-hour total is not enforced.**
- **The 500 MB total is not enforced when the card is created.** Goblet of Fire is 566.1 MB as
  stored (593.6 MB in decimal megabytes) and Yoto created the card. The upper limit, if any, is
  unknown.
- **The per-track 100 MB limit is not checked against uploads.** Tracks of up to 265 MB were
  uploaded and stored as at most 23.2 MB.
- **The per-track 60-minute limit is untested.** The longest track was 50.5 minutes. The longest
  track known to work since is 53.6 minutes, a chapter of *Order of the Phoenix* (Full Cast). A
  29-hour, 1.69 GB track was uploaded once, before single-book transfers split long tracks, and
  Yoto never finished transcoding it ([#232](https://github.com/O-Mutt/AudioYotoShelf/issues/232)).
- **Yoto's bitrate does not follow the source.** A 729 kbps surround source came out at 65 kbps,
  lower than the 127 kbps stereo sources (73–96 kbps).

A [community report](https://yoto.space/questions/post/confused-about-max-limit-for-myo-cards-RbnN8Dq6WZQNJl2)
of an 11 h 34 m / 485 MB card playing agrees.

## 3. What the app enforces

`YotoCardLimits` (config section `Yoto:CardLimits`):

| Key | Default | Checked against |
|---|---|---|
| `MaxTracks` | 100 | projected track count after per-track splitting |
| `MaxTrackBytes` | 100 MB | **estimated transcoded size** of each track: its duration × `TranscodedBitrateKbps`, or its source bytes when the duration is unknown. The playlist transfer splits tracks by the same rule ([#121](https://github.com/O-Mutt/AudioYotoShelf/issues/121)) |
| `MaxTrackDurationSeconds` | 3600 | each track's duration |
| `MaxTotalBytes` | 500 MB | **estimated transcoded size**: total duration × `TranscodedBitrateKbps` |
| `MaxTotalDurationSeconds` | unset (not enforced) | total duration, only when set |
| `TranscodedBitrateKbps` | 100 | used for the size estimate; a little above the measured 65–96 kbps. A best guess, not a guarantee: Yoto's bitrate does not follow the source |

At 100 kbps, 500 MB holds about 11.6 hours.

To restore the documented 5-hour cap, set `Yoto__CardLimits__MaxTotalDurationSeconds=18000`.

A track with no duration (Audiobookshelf reports 0 for files it has not scanned) counts at its
source size, in the card total and against `MaxTrackBytes`, so an unscanned book cannot slip past
the size checks. Startup fails if any limit is zero or negative, or if `TranscodedBitrateKbps` is
not greater than 0.

**Per-track size.** `MaxTrackBytes` is measured on what Yoto stores, not on what the app uploads,
because Yoto accepted Goblet of Fire tracks uploaded at up to 265 MB and stored them as at most
23.2 MB. No upload larger than 265 MB has been tried, so whether Yoto refuses a single upload by
size is not known; the rule rests on that evidence. One rule decides a track's pieces everywhere:
`CardCapacityCalculator.ProjectedTrackCount` for the capacity projection, `TrackSplitter` (the one
split both the playlist and the single-book transfer use), and the Auto grouping's "fits one track"
test (`TrackPlanner`), so a book Auto merges is never split again. At 100 kbps a 60-minute track is about 43 MB, so with the default limits the
60-minute limit is the one that splits a scanned track; the byte limit splits only unscanned tracks,
or scanned ones if the limits are configured lower. A 50-minute, 260 MB source track is one card
track, where the source-size rule made it three.

**How a track is split.** `TrackSplitter` cuts a track into the fewest equal pieces that fit, in one
ffmpeg pass at explicit times (`-segment_times`), so it always gives exactly the pieces it planned:
a 1742-minute track becomes 30 pieces of about 58 minutes. Every kind of transfer titles them
`<track title> - Part k of N` (`TrackPieces.Title`). If ffmpeg gives fewer pieces, the file is shorter
than the length Audiobookshelf reports, and the transfer fails asking for a rescan rather than
naming pieces wrongly.

**Unscanned tracks in a playlist transfer.** A split needs a length to divide, and an unscanned
track's is 0, so before deciding its pieces the playlist transfer reads the downloaded file's real
length with `ffprobe` and splits by that ([#144](https://github.com/O-Mutt/AudioYotoShelf/issues/144)).
If `ffprobe` can't read it, the track is uploaded whole rather than cut at a guess. A book merged
into one track counts as unscanned when any of its files is: the sum of the scanned files' lengths
would be too short, so the merged file is probed too
([#145](https://github.com/O-Mutt/AudioYotoShelf/issues/145)). The capacity
projection, made before anything is downloaded, still counts the track at its source size, so it
can count more pieces than the transfer makes; it never counts fewer.

Sizes in the app's messages are MiB (1,048,576 bytes), shown as "MB".

Because the card total is estimated from duration, source size no longer limits a transfer: a
book Yoto stores as 566 MB was 6.3 GB of source. A playlist transfer deletes each book's temp files
once that book's tracks are uploaded, so peak disk use is set by the largest single book, not the
whole playlist ([#128](https://github.com/O-Mutt/AudioYotoShelf/issues/128)).

Within a book, each intermediate file is deleted as soon as the next step has consumed it
([#133](https://github.com/O-Mutt/AudioYotoShelf/issues/133)): the downloaded files once they are
merged, a single downloaded file once every chapter (or time segment) in range is cut from it, the
chapters of a card-set part once they are merged, and a track over the per-track limit once it is
split. A track that is not split is the file uploaded, so it stays until the book is done, as do
the split pieces. The peak is therefore the moment a step's input and output both exist:

- merged, then split: about **2× its source size** (the downloads and the merged file, then the
  merged file and its pieces);
- cut into chapters from one file, split or not: about 2× (the download and its chapters);
- one file uploaded whole: 1×, or 2× while it is split;
- a multi-file book uploaded file by file: 1×, plus the file being split when one is over the
  limit.

A part of a book split across cards still downloads a single-file book whole, so it peaks at the
source size plus that part's share. Uploading and deleting each track before the next is produced
would not lower these peaks, because every step writes all its outputs before the first upload.

Two folders take this: downloads go to `Transfer:TempDirectory`, and ffmpeg's merged, chapter and
split files go to the system temp folder (`TMPDIR`). The Docker image sets `TMPDIR=/app/temp`, so
both land on the same volume there; outside the image, size both. A download that fails or is
cancelled partway is deleted with the rest of its transfer's temp files
([#131](https://github.com/O-Mutt/AudioYotoShelf/issues/131)), and an ffmpeg run that fails or is
cancelled deletes its own partial output
([#132](https://github.com/O-Mutt/AudioYotoShelf/issues/132)). A hard stop of the process
(container restart, out-of-memory kill, `SIGKILL`) skips that cleanup, so at startup, before the
Hangfire server resumes any job, the app deletes the temp files a stopped transfer left in both
folders ([#139](https://github.com/O-Mutt/AudioYotoShelf/issues/139)). It matches only the exact
names it creates (`pl_<id>`, `<transfer>_<run>_input`/`_track<n>.tmp`, and ffmpeg's `chapter_`,
`audio_`, `segment_` and `concat_` files) and only files written before startup, because outside
the Docker image the system temp folder is shared with other programs.

### Single-book transfers

A book sent on its own (the book page, "One card per book" on a series page, a batch, or a retry)
gets the same check as a playlist, built from the tracks that transfer uploads: one per audio file,
one per chapter of a single-file book, or the whole file. Any of those tracks over the per-track
limits is split, so the check counts the pieces, as for a playlist. The card total is the same
estimate as for a playlist.

**Split tracks** ([#232](https://github.com/O-Mutt/AudioYotoShelf/issues/232)). When the transfer
builds its track list, a track whose length Audiobookshelf reports and that is over the limits
becomes one `TrackMapping` per piece, before anything is downloaded. A piece keeps its source's
inode and chapter index, carries `PartNumber` and `PartCount` (migration `AddTrackMappingParts`;
both null for a whole track), and its `StartTime`/`EndTime` are its own span of the source. Each
piece is its own chapter on the card, titled `<chapter title> - Part k of N`; the pieces of a chapter
share its icon. At upload, the first piece still to send has its source downloaded (or, in a
single-file book, its chapter cut), split into all its pieces in one pass, and the source deleted;
the pieces are deleted when the upload phase ends. A piece already on Yoto from an earlier attempt
is matched by its span and not sent again (see
[transfer-retry-resilience.md](transfer-retry-resilience.md)); when every piece of a source is, the
source is not downloaded. A track Audiobookshelf has not scanned (length 0) has no length to divide
when the list is built, so it is uploaded whole; the capacity check counts it by its source size, so
it counts at least as many pieces as are uploaded. A track Yoto then fails to transcode can be cut
into more, unequal pieces by the person's Split and retry
([transcode-stall-recovery.md](transcode-stall-recovery.md), 5.1); the pieces are then cut at their
recorded spans and are still under the limits.

The book page says before sending which tracks will be split, from `trackSplits` on
`GET /api/libraries/items/{id}` (`BookCapacity.Splits`): "Track 2 (29h 2m) will be split into 30
parts to fit Yoto's per-track limit."

Unless the person chooses to send it anyway (below), a book over the limits is never downloaded:

- **Book page:** `POST /api/transfers/book` answers 409 with `message` and `capacity` (the same
  summary a playlist's 409 carries), and queues nothing. The message names the limit the book is
  over, says that a book in a series can be split across cards by the card plan on its series
  page, and points at "Send anyway". The check runs before the duplicate-transfer check and waits
  at most 15 seconds for Audiobookshelf. If Audiobookshelf is slow or unreachable, the transfer is
  queued and the job checks instead.
- **In the job:** `TransferOrchestrator.TransferBookAsync` checks again after reading the book from
  Audiobookshelf, because the book may have changed since it was queued and series, batch and
  retry transfers are not checked before queueing. An oversized book's transfer is marked Failed
  with the same message. Hangfire does not retry it, and it is not counted in the
  `ays.transfers.failed` metric, because the check worked as intended.
- **"One card per book":** the books that fit are sent. A book that does not is reported among
  the series results as a Failed transfer with the message, shown on the Transfers page and as a
  live "Not sent" update. The request itself only says that such books are reported there:
  checking each book before queueing would mean reading every book in the series from
  Audiobookshelf first.

**Send anyway.** The limits are conservative (Yoto created a 566 MB card), and a book outside a
series has no other route onto Yoto. When the book page shows a capacity refusal, it offers "Send
anyway", which posts the book again with `allowOversized: true`. The endpoint then skips its check,
and the job skips its guard. The choice is stored on the transfer (`CardTransfers.AllowOversized`,
migration `AddCardTransferAllowOversized`), so a retry keeps it. A refused transfer is refused
again on retry. Yoto may refuse a card this large, or it may not play to the end. "One card per
book" never sends an oversized book; send it from its book page instead.

## 4. Open questions

- Whether a card over 500 MB plays end to end (Goblet of Fire, 566 MB), and whether any larger
  total is refused. Until both are known the app keeps 500 MB.
- Whether Yoto refuses a single upload by size. Uploads of up to 265 MB were accepted; nothing
  larger has been tried. The app sends a high-bitrate track of any size as one upload when its
  duration fits ([#121](https://github.com/O-Mutt/AudioYotoShelf/issues/121)).
- Whether Yoto enforces the 60-minute per-track limit. Every transfer splits at the configured
  limit, so the app never has to find out; 53.6 minutes is the longest track known to work.
