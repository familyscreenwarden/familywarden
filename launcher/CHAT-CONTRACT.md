# Family chat: the thread contract

This is the exact shape the launcher UI (and any future kid app) relies on for the family chat. The chat has two
kinds of thread:

- The **family thread**: everyone in the family (every kid and the parents) sees it.
- A **private thread** per kid: only a parent and that one kid see it. A kid has exactly one private thread, with
  their parents.

On the server a message is one `family_chat` row with two id columns:

- `kid_id` = who wrote it. `NULL` means a parent wrote it.
- `to_kid` = which thread it is in. `NULL` means the family thread; a kid id means that kid's private thread.

So, for a kid "Max":

| message | `kid_id` | `to_kid` |
| --- | --- | --- |
| a parent writes to the family | `NULL` | `NULL` |
| Max writes to the family | Max | `NULL` |
| a parent writes privately to Max | `NULL` | Max |
| Max replies in his private thread | Max | Max |

A kid can only ever write to the family thread or **their own** private thread, so `to_kid` is never another kid's id
for a kid-written message.

## Kid-device API (`/api/warden`, header `Authorization: Bearer <device token>`)

### `POST /api/warden/launcher` — the answer carries two lists

Besides `kid`, `chores`, `choreMinutes`, `dayText` and `bedtimeText`, the answer has:

- `chat`: the **family thread** — the last 40 messages of the last 7 days, oldest first.
- `dm`: this kid's **private thread** with a parent — the last 40 messages of the last 7 days, oldest first.

Both are always arrays (possibly empty). A phone sees only the family thread plus its own kid's private thread;
it never receives another kid's private messages. Each item in both lists has the same shape (unchanged from before):

```json
{ "id": "<uuid>", "who": "Max", "mine": true, "emoji": null, "color": "#4f61b8", "text": "hi", "at": "<ISO 8601>" }
```

- `who`: the first name of the kid who wrote it, or the parent's display name (see `parentName`), falling back to
  `"Parent"` when no name is set.
- `mine`: true when this device's kid wrote it.
- `color`: the writer kid's colour, or the periwinkle accent for parent messages.
- `emoji`: always `null` (reserved).

`chat` keeps the exact shape it had before this change, so an older app that ignores `dm` still works: it simply
shows the family thread as it always did.

### `POST /api/warden/launcher/act` — sending a message

```json
{ "action": "chat", "text": "<up to 300 chars>", "to": "dm" }
```

- `to`: `"dm"` sends to **this kid's own private thread**; absent or `"family"` sends to the family thread.
  Any other value is treated as `"family"`. A kid can never target another kid's thread.
- Limits are unchanged: 300 characters, 6 messages a minute per kid (counted across both threads together).
- Answer: `{ "ok": true, "message": "" }`, or `{ "ok": false, "message": "…" }` (empty text, too long, too fast).

## Parent API (cookie session)

- `GET /api/chat/threads` → `{ threads: [{ kidId, name, color, lastAt, lastText }] }`: the conversation list. The
  first entry is the family thread (`kidId: null`, `name: "Family chat"`); then one per kid. `lastAt`/`lastText` are
  the newest message in that thread, or `null` when it is empty.
- `GET /api/chat?thread=family|<kidId>` → `{ maxLength, messages: [{ id, kidId, from, color, text, at }] }`:
  one thread, newest 200 of the last 30 days, oldest first. `thread` defaults to `family`. A `kidId` that is not one
  of this family's kids (or any non-kid id) answers 404.
- `POST /api/chat { text, thread? }` → `{ message }`: a parent posts to a thread (`thread` as above; default family).
- `DELETE /api/chat/:id`: removes a message from any thread (scoped to the family).

The parent's display name is `account.parentName` from `GET /api/me`, set through `PATCH /api/account { parentName }`
(1–40 characters, trimmed; empty or null resets it to the default `"Parent"`).
