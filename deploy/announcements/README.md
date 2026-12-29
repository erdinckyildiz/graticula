# The announcements file

`announcements.json` is served at `https://graticula.com/announcements.json`. Every server that is not told otherwise reads it once a day and shows its
administrators what concerns them ([ADR-382](../../docs/adr/ADR-382-an-organization-and-the-project-may-say-something-to-whoever-opens-studio.md)).
Copy it to the site after a change. Use it only for this software: a security release, a version that goes out of support, a change that needs work
before an upgrade.

```json
{
  "announcements": [
    {
      "announcementId": "2027-01-postgresql-13",
      "title": "PostgreSQL 13 is not supported from 2.2",
      "description": "Move the platform database to PostgreSQL 14 or newer before you upgrade.",
      "linkText": "Read the release notes",
      "linkUrl": "https://github.com/erdinckyildiz/graticula/releases",
      "severity": "important",
      "publicationDate": 1798761600000,
      "expirationDate": 1830297600000,
      "from": "2.0.0",
      "before": "2.2.0",
      "translations": { "tr": { "title": "PostgreSQL 13, 2.2 sürümünden itibaren desteklenmiyor" } }
    }
  ]
}
```

| Field | |
|---|---|
| `announcementId` | Letters, digits and hyphens, at most 64. Never used again: a dismissal is kept by it. |
| `title`, `description` | Plain text, at most 200 and 1,000 characters. |
| `linkUrl`, `linkText` | Optional. Only `https://graticula.com/…` and the project's repository on GitHub; a server drops any other. |
| `severity` | `critical`, `important` or `information` (the default). |
| `publicationDate`, `expirationDate` | Milliseconds since 1970. Not shown before the first, nor after the second. |
| `from`, `before` | Optional versions: shown from the first one on, and until the second, which has the repair. |
| `os` | Optional: `windows` or `linux`. |
| `translations` | Optional, by language (`tr`, `de`, `es`, `hi`, `ar`): `title`, `description`, `linkText`. |

A server reads at most 256 KB, and leaves out an announcement that it cannot read.
