# ADR-369 — A customer scans their fridge frame by frame, and no photo is stored or enters a conversation (#2511), amending ADR-151, ADR-204 and ADR-365

**Decision.** The BFF's assistant gains a scan, at `/v1/assistant/scans`: a
customer's client opens one, sends camera frames one at a time, and each answer
holds the products found so far, the customer's regular products not seen yet
and a hint for where to point the camera next, until the hint says the whole
fridge was seen
([E.6.23](../appendix-e-reference-domain.md#e623-the-fridge-scan)). The owner
decided that the images are not stored and go to the provider the assistant is
configured with.

**A photo lives in the request that brought it.** It is a raw JPEG of at most
`PhotoScanEndpoints.MaxFrameBytes`, read into memory. `CleanJpeg` takes out
what a camera writes beside the picture, its place and time among it, and any
bytes after it. `FrameReader` sends the rest to the provider in one round of
its own, outside every conversation, as the core's new `PhotoMessage`, which the
Anthropic adapter never marks for the prompt cache. What `PhotoScans` holds
between frames, until `AssistantOptions.ScanLifetime`, is the names found, the
ids and names of the customer's regular products, their language and the parts
of the fridge seen.

**The scan is off unless `Assistant:PhotoScan` is on**, and with a real
provider the host then refuses to start until `Assistant:PhotoRetentionDays`
says how long that provider keeps what it is sent. The notice a client reads
before the camera opens is the server's text and states that number.

**The model answers in a closed form.** It calls one tool, `report_frame`, whose
input the host checks. A hint and a part of the fridge come from closed lists,
so a client words them in its own language, and a product's name is one short
line. A regular product is named by its number in the list the model was sent,
and the host, not the model, works out which were not seen.

**The customer's regular products are read once, when the scan opens**, by
[ADR-365](ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)'s
hop and under the token of that request. Those that lapsed, or that Ordering has
no name for, are left out. A scan
whose read failed, or whose customer switched the profile off, says so and
still finds products.

**A frame spends the budgets a turn does.** Its tokens count to the daily
budgets of
[ADR-204](ADR-204-the-bffs-assistant-caps-daily-tokens-bounds-event-streams-and-sizes-its-caller-limit-1970-1972.md),
at an estimate where the round was cut short, and `FramesPerMinute`,
`PhotoScan.MaxFrames` and `PhotoScans.MaxReading` bound a customer's minute, a
scan and the host. Opening a scan spends the customer's `TurnsPerMinute`, as
opening a conversation does.
**Why.** A photo in a conversation would sit in the replica's memory for
`IdleTimeout` and go to the provider again with every later turn, which is
storing it under another name. A route of its own holds it for seconds. A form
upload was rejected because the framework spools a large file to disk.

One photo does not show a fridge, so the owner asked for a guided scan. The
frames are separate requests and not a stream because each needs an answer
before the client knows which frame to send, and a request that fails costs one
frame. The answer is the response and not an event on a stream, since it is one
short object and the next frame waits for it.

A photo taken at home carries where home is, and nothing here needs it. Only
JPEG is taken because one format is one thing to clean, and every camera and
browser writes it.

The retention key is there because the owner asked that the provider's
retention be checked before the scan is switched on. A sentence in a runbook can
be skipped, and a host that does not start cannot.

A product is not matched to the catalogue. A search for "oat drink" would answer
with the nearest name, and a client showing it as what the customer has at home
would be stating a guess. A client offers its own search from the name.
**Consequences.** A request now waits on a model's answer, where under
[ADR-151](ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)
the provider kept only the status route waiting, for its cached probe.
`FrameReader.ReadTimeout` bounds it inside `ServiceOptions.OperationTimeout`,
with the SDK's own retries within it and no breaker, so while the provider is
slow each frame waits that long before its 503. The wait holds one of
`PhotoScans.MaxReading` places and nothing of another route's. A frame's upload
holds the same place, so `PhotoScanEndpoints.UploadTimeout` ends a slow one with
a 408 and leaves the model its own time. The time a real model takes for a frame
was not measured.

The provider sees the inside of a customer's home and whoever stands in it.
The model is told never to report a person, a paper or a medicine, and the
notice asks the customer to keep them out of the picture. Both are requests and
no guarantee. The names of what the customer buys regularly go with every frame,
which ADR-365 sent only when the customer asked. Opening a scan is that asking,
and the notice says it.

How long the provider keeps a photo is the provider's to honour and the
operator's to have read correctly, and nothing here can check the number.

A frame turned on its side by its metadata alone reaches the model on its side,
because the note that says so is metadata too. A client draws the frame upright
before it sends it. No chart renders the scan's keys, so a deployment that wants
it adds them.

An answer that was lost is not sent again. The frame is counted, and its
products are in the next answer if the model had finished with it; a connection
lost before that costs the frame. A scan ends with its replica, as a
conversation does.

**Amended by
[ADR-424](ADR-424-a-fridge-scans-frame-uploads-in-a-place-of-its-own-3014.md)**:
a frame's upload holds one of `PhotoScans.MaxUploading` places, and a reading
place only once it has arrived.

**Amended by [ADR-454](ADR-454-the-bff-keeps-a-services-part-in-files-of-its-own-3032-amending-adr-443.md)**: the scan asks
`IRegularPurchases`, which Ordering's part of the host registers. A host without
it opens a scan with no list and says `unavailable`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
