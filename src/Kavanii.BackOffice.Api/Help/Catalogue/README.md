# Back Office help catalogue

Each `*.json` file here is one area of the Back Office help (the Help panel, `?`). The server merges them at start.
Tests (`HelpCatalogueTests`) fail when a menu page or Growth tab has no screen, a guide points at a screen or guide
that doesn't exist, a permission isn't in `Permissions.cs`, or keys repeat. When you change a screen, change its
guide in the same commit.

```json
{
  "area": "Billing",
  "screens": [
    { "route": "billing/money", "label": "Money", "purpose": "One or two sentences.",
      "permissions": ["billing.money:edit"], "guides": ["billing-ask-refund"] }
  ],
  "guides": [
    { "key": "billing-ask-refund", "title": "Refund a payment", "screen": "billing/money",
      "permissions": ["billing.money:edit"], "starter": false,
      "summary": "One sentence.", "steps": ["Open ...", "Select **Refund** ..."], "tips": ["..."],
      "faqs": [{ "q": "...", "a": "..." }],
      "questions": ["how do i refund a practice"], "keywords": ["refund", "money back"], "related": ["billing-approve"] }
  ],
  "terms": [{ "term": "MRR", "meaning": "...", "screen": "revenue" }],
  "notAvailable": [{ "words": ["delete a customer"], "reply": "..." }]
}
```

- `route` is the address after `#/`: `billing`, `billing/money`, `marketing/scorecard`. The page itself is the route
  with no slash.
- `permissions`: any one of them is enough; empty means everyone signed in.
- `starter: true` puts a guide in "For your role" for people who hold its permissions.
