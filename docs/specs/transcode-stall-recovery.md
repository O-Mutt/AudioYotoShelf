# Spec: a track Yoto will not transcode

**Status:** Implemented (issues #233, #244).
**Scope:** how long a book transfer waits for Yoto to transcode a track, what tells the watchdog it
is still waiting, what the person can do when a track never finishes, and how a run that starts
is kept from overwriting a Failed or Cancelled written by someone else.

## 1. Problem

A transfer sat on "Transcoding track 2/23 on Yoto…" for about 30 minutes, then failed with a
generic timeout. Track 2 was a 29-hour, 1.69 GB file.

- Yoto answered every status poll with no phase and no percent, even for tracks that finished, so
  the run reported no progress while it waited. The watchdog's 30 minutes and the flat poll budget
  (360 polls of 5 s) ran out together.
- At startup the watchdog failed the transfer; a second later Hangfire ran the job it had
  re-queued at shutdown, and that run set the row back to `UploadingToYoto`.
- The message did not say which track failed or why, and the only way forward was Retry, which
  uploaded the same track and waited as long again.

## 2. Transcode wait

`IYotoService.UploadAndTranscodeAsync` has an overload that takes a `YotoTranscodeWait`: how long to
wait, and an `IProgress<YotoTranscodePoll>` told after every poll Yoto answered without a result,
whether or not it gave a percentage. A poll that failed and is being retried is not reported. The
overload without a wait (used by the card send) waits 30 minutes, as before.

The wait is counted in polls of 5 s, so it does not depend on how fast Yoto answers. When it runs
out, `YotoService` logs the last raw response body at Information level, because the shape Yoto
returns while it reports nothing is still unexplained, and throws `YotoTranscodeTimeoutException`.

A book transfer gives each track `TransferTimeouts.TranscodeTimeoutFor(track length)`:

| Key | Environment alias | Default | Meaning |
| --- | --- | --- | --- |
| `Transfer:TranscodeTimeoutFloor` | `TRANSFER_TRANSCODE_TIMEOUT_FLOOR` | `00:30:00` | Least time any track gets, and what a track of unknown length gets |
| `Transfer:TranscodeTimeoutPerAudioHour` | — | `00:10:00` | Time per hour of the track's audio, when that is more than the floor |
| `Transfer:TranscodeTimeoutCeiling` | `TRANSFER_TRANSCODE_TIMEOUT_CEILING` | `02:00:00` | Most time any track gets |

A 22-minute track took about a minute in production, under 3 minutes per audio hour, so 10 minutes
per hour allows several times that. A 5-hour track gets 50 minutes; the 29-hour track gets the
2-hour ceiling. Startup fails on a zero or negative value, and on a ceiling shorter than the floor.

## 3. Heartbeat while Yoto transcodes

Every reported poll is progress for the watchdog (`IProgressHeartbeat.TransferProgressedAsync`,
throttled by `ProgressWriteInterval`), so a slow transcode that is still being polled is never
failed as stalled. The step text:

| Poll | Step |
| --- | --- |
| Yoto gave a percentage | "Transcoding track 2/23 on Yoto… 45%", the same as the progress line |
| No percentage, under a minute | "Transcoding track 2/23 on Yoto…" |
| No percentage, a minute or more | "Waiting for Yoto to transcode track 2/23 (12 min)" |

A live message goes out only when the words change, about once a minute; the polls in between
only write the heartbeat.

## 4. A track that never finishes

When the wait runs out, the run marks the track `TrackMapping.TranscodeFailed` and fails the
transfer with `TrackTranscodeFailedException`. The message names the track, its length and size,
the time waited, and what to do:

> Yoto did not transcode track 2 'Pt(2)' (55 min, 1.69 GB) within 30 min. Split and retry to cut it
> into shorter pieces, or skip this track to finish the card without it. Tracks already on Yoto are
> kept.

The ending names only the actions the page will offer (section 5): with no other track to put on the
card it says "Split and retry to cut it into shorter pieces."; for a track that cannot be split it
says to skip it or "split the file into shorter parts in Audiobookshelf and send the book again";
with neither, only the last. The job services catch the exception and do not let Hangfire retry it.

## 5. What the person can do

`TransferResponse.failedTrack` describes the failed track of a Failed transfer: its id, its 1-based
number, title, length, size, and `actions`, the actions offered for it. `FailedTracks.Describe`
builds it, and the endpoint checks the requested action against the same list, so the page never
shows a button the server refuses.

`POST /api/transfers/failed-track/{transferId}` with `{ "action": "Skip" | "Split" }`:

| Result | Response |
| --- | --- |
| Applied; the transfer is Pending and the retry job is queued | 202 |
| The transfer is not Failed on a track, or changed meanwhile | 409 |
| The action is not offered for this track | 409 |
| Not the caller's transfer | 404 |

- **Skip this track** is offered when another track that is not skipped remains. It sets
  `TrackMapping.Skipped`. The retry keeps a skipped row as it keeps a row already on Yoto
  ([transfer-retry-resilience.md](transfer-retry-resilience.md)), so the track is neither downloaded
  nor uploaded, and leaves it off the card. Tracks already on Yoto are reused (#116).
- **Split and retry** is offered when the track is at least 10 minutes long (section 5.1). It cuts
  the track into shorter pieces and sends those.
- **Retry** stays, and uploads the track again with the same wait. **Cancel** is for a running
  transfer; a failed one is already stopped and can be deleted.

### 5.1 Split and retry

`FailedTracks.ActionsFor` offers Split when the track's length is at least
`2 * TrackPieces.MinimumRetryPieceSeconds` (2 x 5 minutes), so no piece is shorter than 5 minutes. Pieces
that short are far below anything Yoto has stalled on (a 22-minute track took about a minute), and more
of them would only use up the card's 100 tracks.

**Piece length.** `ResolveFailedTrackAsync` cuts the track into
`max(2, splitter.Plan(start, end).Count)` equal pieces: halves, unless the per-track limits already ask
for more. A track the splitter would have cut (one saved before #232, or a limit lowered since) gets
the limit's piece count, so a piece is never over the per-track limit, and every piece is shorter than
the track that failed. A 55-minute track becomes two of 27.5 minutes; a 3-hour one, three of an hour.

The failed `TrackMapping` is replaced by one row per piece in the same save that reopens the transfer,
so the status check of section 6 covers it: when Cancel or the watchdog wrote the status first, nothing
is saved and the endpoint answers 409. The pieces share the source's `AbsFileIno` and `ChapterIndex`,
store their span of the source in `StartTime`/`EndTime` (cut by `TrackPieces.Spans`, the same function
the splitter cuts with), and `TranscodeFailed` is cleared with the old row. Every other row, uploaded
ones included, is untouched.

**A piece that fails again** (offered Skip, and Split while it is at least 10 minutes) is cut inside
its own span. The chapter's pieces are then numbered 1..N again, in span order, so "Part k of N" stays
true for the whole chapter: pieces 1-3 of 3 with piece 3 split in two become 1-4 of 4. Siblings keep
their spans, which is how a retry recognises what is already on Yoto, so a piece on Yoto stays on
Yoto. Only its number and the card title (taken from `DisplayTitle` when the card is built) change:
"Part 2 of 3" becomes "Part 2 of 4". The chapter's pieces are no longer equal, so the retry cuts the
source at the pieces' real boundaries (`ITrackSplitter.SplitAtSpansAsync`), not at N equal parts.

**The retry keeps the layout.** The track list is rebuilt from Audiobookshelf on every retry. When the
rows left by the earlier attempt cover a track's whole span, without gaps, in more pieces than the
limits ask for, they are the layout; otherwise the plan applies. Without this a Retry (or the
automatic one) after a Split would plan the whole track again and drop the pieces. A row from the
earlier attempt that is matched by (inode, start, end) also takes the new part number and count.

**A track with no length.** Audiobookshelf reports 0 for a file it never scanned
([#240](https://github.com/O-Mutt/AudioYotoShelf/issues/240)). Its row has no span to divide, and the
file is not on disk when the person chooses, so Split is not offered for it: the only action is Skip,
and the message tells the person to split the file in Audiobookshelf. Handling it would need the
download and a probe of the file's length after the person chose, and a place to remember the choice
until then, which is more than a schema-free change can carry. It can be offered once #240 gives such
a track its length before the upload; the row then has a span like any other.

The Transfers page shows a button for each offered action next to Retry. Split and retry has a line
under the error: "Split and retry cuts this track into shorter pieces and sends them. Tracks already on
Yoto are not uploaded again."

The track list shows a skipped track as "Skipped, not on the card" ("2 of 3 tracks on Yoto, 1 skipped").

## 6. A run cannot overwrite the watchdog or Cancel

`CardTransfer.Status` is the row's concurrency token: every update is made only if the status is
still what that database context last read. A heartbeat or progress write that leaves the status
alone is not affected.

A run of the book or retry job that finds an existing row resets it to Pending only when the run
may start:

| Row | The run |
| --- | --- |
| Pending, or an active status (resumed after a restart) | starts |
| Failed with `CanAutoRetry` | starts: the last run failed on an error Hangfire retries by itself |
| Failed without it (the watchdog, a refusal, a failed track), Cancelled, Completed | returns it as it is |

The reset is saved against the status it read. When the watchdog or Cancel wrote another status in
between, the save is refused, the row is read again and the decision is made on what they wrote.
The run's own end (Failed, Cancelled, Completed) is saved the same way; when someone else ended it
first, their status stands and the run stops with their outcome. The watchdog saves each transfer
on its own and leaves one that moved on after its query read it.

Retry is the person's choice, so it reopens the row before the job is queued:
`TransfersController.RetryTransfer` calls `ITransferOrchestrator.PrepareRetryAsync`, which moves a
Failed or Cancelled transfer to Pending (409 otherwise), and then queues `ExecuteRetryTransferAsync`.
The job itself no longer reopens anything, so the same job re-run by Hangfire after a restart
cannot undo a Failed the watchdog wrote in between. Two Retry presses at once reopen it once.

Migration `AddTranscodeStallRecovery` adds `CardTransfers.CanAutoRetry`, `TrackMappings.Skipped`
and `TrackMappings.TranscodeFailed`, all `boolean not null default false`.

## 7. Known gaps

- A card send (`PlaylistTransferOrchestrator`) still waits the flat 30 minutes and reports no
  progress while Yoto transcodes. Its tracks are split under the card limits first, so its
  transcodes are short.
- A retry job queued before this change, whose transfer is still Failed, now does nothing when it
  runs; press Retry again.
- A status Yoto reports as failed is not read; such a track waits out its budget.
