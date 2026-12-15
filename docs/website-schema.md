# Structured data (JSON-LD) in published pages

Blog posts and landing pages that the Back Office publishes to the website (from the Growth studio: `seo-article` and
`landing-page` items) carry schema.org structured data in their Markdown front matter. The website prints it in the
page `<head>`.

## Front matter

A `schema` field holds the JSON-LD as one line of JSON (which is also valid YAML, so the front matter parser gives the
site an object):

```yaml
---
title: "Five ways to cut no-shows"
slug: "five-ways-to-cut-no-shows"
date: 2026-12-15
schema: {"@context":"https://schema.org","@graph":[{"@type":"Organization", ...},{"@type":"BlogPosting", ...}]}
---
```

On the website, render it once per page:

```html
<script type="application/ld+json">{JSON.stringify(frontMatter.schema)}</script>
```

If `schema` is missing, print nothing.

## What is generated

Everything sits in one `@graph`.

| Page | Types |
|---|---|
| Blog post | `Organization`, `BlogPosting` (headline, description, datePublished, dateModified, author and publisher, image when there is one, mainEntityOfPage, keywords), `BreadcrumbList` (Home, Blog, post), and `FAQPage` when the body has an H2 "FAQ" or "Frequently asked questions" with H3 questions and the answer text under each |
| Landing page | `Organization`, `SoftwareApplication` (name, applicationCategory `BusinessApplication`, operatingSystem `Web`), `BreadcrumbList` |

- The organisation name, website and description come from the Brand profile (product name, website, summary). The
  website address and URL prefixes come from `Website:SiteUrl`, `Website:BlogUrlPrefix` and `Website:PagesUrlPrefix`.
- A price (`offers`) is added to the landing page only when `Website:PriceAud` is set to a real price. Nothing is
  invented, and no ratings or reviews are ever generated.
- Dates are the publish date. Republishing updates them.

## Checks

Before publishing, the JSON-LD is checked: required fields present, web addresses absolute, no empty strings. If a
check fails (for example the article has no meta description, or `Website:SiteUrl` isn't set), the page is published
**without** `schema` and the studio item's **Structured data** card lists the problems. The card shows the generated
JSON read-only (`GET /api/marketing/studio/items/{id}/schema`).

## Turning it off

Set `Website:Schema` to `false` (Admin, Settings, Website: "Add structured data to pages"). Pages are then published
without a `schema` field.

## Audit

The SEO audit's "no structured data" finding notes that studio-published pages include it. Pages published before this
change need to be published again to gain it.
