# Flint 4 Development Fund maintenance

Update [`flint4-fund.json`](flint4-fund.json) after reviewing the aggregate, confirmed RouterPilot contribution total. The document is intentionally public and must contain no donor identities, transaction records, account details, API keys, or payment credentials.

1. Enter the confirmed aggregate USD amount in `confirmedAmount`. Use the gross contribution basis consistently, including historic and future confirmed contributions; subtract confirmed refunds from the aggregate.
2. Update `lastUpdated` with an ISO 8601 timestamp including its offset (normally UTC, for example `2026-12-20T14:30:00Z`).
3. Set `campaignStatus` to the current public milestone, such as `fundraising-in-progress`, `goal-reached`, `hardware-purchased`, `hardware-received`, `hardware-testing-underway`, or `campaign-completed`.
4. Optionally replace `message` with a short public progress update. Do not add donor details.
5. Commit and publish the JSON file to the default GitHub branch. RouterPilot reads the raw GitHub document when the About page opens, caches a valid result for six hours during that application session, and retains a valid cached value if a later retrieval fails.

The currency is fixed to USD. Do not add a live exchange rate or automatically change the target. The initial $425 target was rounded from the UK Flint 4 price (£330.99) using the Bank of England 17 December 2026 reference of 1 GBP = 1.2749 USD (about $421.98). The owner may deliberately adjust `targetAmount` in this document if the public hardware cost changes. Convert any non-USD contribution with a documented, consistent method before adding it, and do not double-count platform transfers. The application shows the exact published amount, including any amount above the $425 target; the thermometer itself stops at 100% and marks the goal as reached.
