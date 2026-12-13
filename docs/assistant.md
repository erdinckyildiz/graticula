# The assistant inside Studio

Graticula Studio has an **Assistant** panel. A member writes what they need, for example *"make a field form for the
trees layer"*, and the assistant makes it. It uses the same tools as an AI client connected over MCP
([mcp.md](mcp.md)), and it has the rights of the member who uses it, no more.

There are also small **helpers** beside some fields. They write questions in the form designer, suggest an item's
details, and write a filter or an Arcade expression from a description.

The design is [ADR-346](adr/ADR-346-an-assistant-inside-studio.md) and
[ADR-348](adr/ADR-348-the-assistant-in-every-place.md).

## For an administrator: turn it on

The assistant uses your organization's own API key, or a model server that you run. Graticula does not include a key.

1. Get an API key from the provider:
   - Anthropic (Claude): platform.claude.com/settings/keys, in the Claude Console
   - OpenAI: platform.openai.com/api-keys
   - An OpenAI-compatible server (Azure OpenAI, Ollama, vLLM, LM Studio): its address, and a key if it asks for one.

   A Claude or ChatGPT subscription is not an API key. The provider bills API use separately, to the account that owns
   the key. The connection form links to the provider's keys page and lists the steps, so you can also start there.
   No username and password can take the place of the key: neither provider gives a key for them.
2. In Studio, go to **Organization › Settings › AI assistants › Assistant**.
3. Under **Connections**, click **Add a connection**. Give it a name, choose the provider, and paste the key. For a
   compatible server, also give its address, for example `http://ollama.internal:11434/v1`. Click **Keep this
   connection**. The key is tried at once, and a key the provider refuses is said beside the field.
4. Under **Where each is used**, choose a connection and a model for each place:
   - **Studio conversation**: the Assistant panel in Studio.
   - **Map Viewer conversation**: the Assistant panel in Map Viewer.
   - **Form helper**, **Arcade helper**, **Filter helper**, **Item details helper**: the buttons beside fields.

   The first connection you add is used in every place. Choose another connection for a place to send that place's
   data somewhere else, for example the item details helper to a local model. Choose **None** to turn a place off: its
   button is not shown.
5. For Anthropic, leave the model empty to use `claude-opus-5-5`. For OpenAI and compatible servers, click **List
   models** and choose one.
6. If you want the assistant to publish, share or delete items and manage members, turn on **Offer administration
   tools**. Only members whose role allows these actions can use them.
7. Click **Save**. Studio first tries each new key and each new address, and does not save one that is refused.

Keys are stored encrypted. After you save, a connection shows only that a key is set and its last four characters. To
replace a key, edit the connection and paste a new one.

**A server on your own network.** Graticula refuses a compatible address that is private or on the same machine
(`localhost`, `10.x`, `192.168.x`), because the server would call it. To use Ollama beside Graticula, set
`Graticula__AssistantAllowPrivate=true` in the server's environment.

**Who may use it.** The role privilege **Use the assistant** (`features:useAssistant`) decides. Every built-in role has
it except Viewer. Give it to a custom role where that role's privileges are chosen.

**What leaves the server.** Each message, what the screen shows (the item, the map and its layers), and the content the
assistant reads to answer are sent to the provider of that place's connection, under your organization's account. If
your organization must not send its data to a third party, use a compatible server that you run, or do not turn the
assistant on.

The same setting is `GET` and `PUT /admin/settings/assistant` (privilege `admin:manageServer`):

```json
{
  "connections": [
    { "id": "claude", "name": "Claude", "provider": "anthropic", "key": "<the key>" },
    { "id": "local", "name": "Ollama", "provider": "compatible", "endpoint": "http://ollama.internal:11434/v1" }
  ],
  "uses": {
    "chat": { "connection": "claude", "model": null },
    "details": { "connection": "local", "model": "llama3.1" }
  },
  "admin": false
}
```

A connection that is sent without `key` keeps the key it has, if its provider and address did not change.

## A monthly budget

An administrator can cap what the assistant spends (ADR-348 §5.8). In **Organization › Settings › AI assistants › Assistant**, *Monthly
budget* has two fields: tokens per month for the whole organization, and tokens per month for each member. Tokens are what
a provider bills by — the text sent to the model plus the text it writes back — as the provider reports them; a compatible
server that reports none counts as zero. An empty field is no limit. The same two numbers are `monthlyTokens` and
`memberMonthlyTokens` in the setting.

- The month is the calendar month in UTC. At the limit the server answers `429` with the limit reached and the day it
  resets (the first of next month), for a conversation turn and for the small helpers alike.
- A turn that has begun finishes; it is not cut between its model calls, so a turn can pass the limit by what one loop
  costs. A turn that only answers changes already waiting for approval is let through.
- The panel says so at 80% of the tighter limit, and turns sending off when it is used up.
- `GET /admin/settings/assistant/usage?month=YYYY-MM` (administrators) answers the month's tokens by member, place and
  model, and the organization's total. Usage is kept per organization.

## For a member: use it

1. Click **Assistant** in the top bar. On a phone, it is the speech-bubble button.
2. Write what you need and press Enter. Shift+Enter starts a new line. An empty panel offers a few questions that fit
   the page you are on.
3. Choose how changes are made with the **Ask before making changes** switch above the message box:
   - **On** (the default): before the assistant makes or changes anything, it shows the change with **Approve** and
     **Decline**. It finds and reads things without asking.
   - **Off**: it makes changes without asking. A warning under the switch says so while it is off.

   This browser remembers your choice. The icons in the message box attach data and, on a map, mark a point or draw a
   shape. Their names show when you point at them.
4. Each step shows the tool the assistant used. Open it to see its inputs, for example the where clause of a query.
5. **Undo** under a step puts back what it changed. An item it made goes to the recycle bin. The next message tells the
   assistant what you undid.

The assistant knows the page you opened it on: the item, map or service. Items it makes are private to you until you
share them. The conversation stays in the browser tab. It is gone when you close the tab, sign out or click **New
conversation**.

### The helpers

Where a helper is on, a button is shown beside the field:

| Where | Button | What it does |
|---|---|---|
| Form designer, **Add** tab | **Write questions with the assistant** | Adds questions from a description, where Add would put them |
| An item's details editor (service, web map, file) | **Suggest with the assistant** | Fills title, summary, description and tags |
| A form's **Inbox** filter | **Write with the assistant** | Writes the where clause |

The helper writes a draft. Nothing is saved until you click the screen's own **Save**. **Undo** in the helper's box
puts back what the fields held.

## Limits

- One message lets the assistant take at most 16 steps. When it stops, write *go on*.
- One answer is at most 8,192 tokens. A helper's answer is at most 4,096.
- What the screen shows is sent up to 16 KB.
- When the provider refuses (a wrong key, no credit, a rate limit), the panel says what to do. An administrator also
  sees the provider's own message.
