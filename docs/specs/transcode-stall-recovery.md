# Spec: a track Yoto will not transcode

**Status:** Implemented (issue #233). Split and retry waits on the track splitter from #232.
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

> Yoto did not transcode track 2 'Pt(2)' (29 h, 1.69 GB) within 2 h. Skip this track to finish the
> card without it, or split the file into shorter parts in Audiobookshelf and send the book again.
> Tracks already on Yoto are kept.

With no other track to put on the card, the message ends "Split the file into shorter parts in
Audiobookshelf and send the book again." The job services catch the exception and do not let
Hangfire retry it.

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
- **Split and retry** is part of the API and the page but is never offered yet. When the #232
  splitter merges, `FailedTracks.ActionsFor` offers it for a track the splitter can cut, and the
  `FailedTrackAction.Split` case of `TransferOrchestrator.ResolveFailedTrackAsync` marks the track to
  be split on the retry.
- **Retry** stays, and uploads the track again with the same wait. **Cancel** is for a running
  transfer; a failed one is already stopped and can be deleted.

The Transfers page shows a button for each offered action next to Retry, and the track list shows a
skipped track as "Skipped, not on the card" ("2 of 3 tracks on Yoto, 1 skipped").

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
