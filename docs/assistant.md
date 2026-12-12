# The assistant inside Studio

Graticula Studio has an **Assistant** panel. A member writes what they need, for example *"make a field form for the
trees layer"*, and the assistant makes it. It uses the same tools as an AI client connected over MCP
([mcp.md](mcp.md)), and it has the rights of the member who uses it, no more.

The design is [ADR-346](adr/ADR-346-an-assistant-inside-studio.md).

## For an administrator: turn it on

The assistant uses your organization's own API key. Graticula does not include a key.

1. Get an API key from the provider:
   - Anthropic (Claude): console.anthropic.com
   - OpenAI: platform.openai.com

   A Claude or ChatGPT subscription is not an API key. The provider bills API use separately, to the account that owns
   the key.
2. In Studio, go to **Organization › Settings › Assistant in Studio**.
3. Choose the provider and paste the key. When you save, Studio first tries the key with the provider and does not
   save a key that the provider refuses.
4. Choose a model. For Anthropic, leave the field empty to use `claude-opus-5-5`. For OpenAI, click **List models** and
   choose one: Graticula does not name an OpenAI model of its own.
5. If you want the assistant to publish, share or delete items and manage members, turn on **Offer administration
   tools**. Only members whose role allows these actions can use them.
6. Click **Save**.

The key is stored encrypted. After you save, the setting shows only that a key is set and its last four characters. To
replace the key, paste a new one. To turn the assistant off, choose **Off**.

**What leaves the server.** Each message, and the content the assistant reads to answer it, is sent to the provider
under your organization's account. If your organization must not send its data to a third party, do not turn the
assistant on.

The same setting is `GET` and `PUT /admin/settings/assistant` (privilege `admin:manageServer`):

```json
{ "provider": "anthropic", "key": "<the key>", "model": null, "admin": false }
```

## A monthly budget

An administrator can cap what the assistant spends (ADR-348 §6). In **Organization › Settings › Assistant**, *Monthly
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
2. Write what you need and press Enter. Shift+Enter starts a new line.
3. Choose how changes are made:
   - **Ask me first** (the default): before the assistant makes or changes anything, it shows the change with
     **Approve** and **Decline**. It finds and reads things without asking.
   - **Make them directly**: it makes changes without asking.

   This browser remembers your choice.

Items that the assistant makes are private to you until you share them. The conversation stays in the browser tab. It
is gone when you close the tab, sign out or click **New conversation**.

## Limits

- One message lets the assistant take at most 16 steps. When it stops, write *go on*.
- One answer is at most 8,192 tokens.
- When the provider refuses (a wrong key, no credit, a rate limit), the panel says what to do. An administrator also
  sees the provider's own message.
