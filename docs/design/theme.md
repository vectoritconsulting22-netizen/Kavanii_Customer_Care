# Theme

All staff apps and the default messenger widget use the Kavanii brand from dev.kavanii.com.au. `packages/shared/src/tokens.ts` holds these values and generates the stylesheets. Components use semantic tokens rather than hex values, and lint rejects hex colours in components.

## Sources

| Source                                                                      | Provides                                                              |
| --------------------------------------------------------------------------- | --------------------------------------------------------------------- |
| `dev.kavanii.com.au/assets/css/site.min.css`, `:root`, read 5 November 2026 | Brand colours, Poppins, shadows, focus colour                         |
| `dev-prestage-frontend-repo/src/theme/_kavanii-tokens.scss`                 | App-density radius and control height, status backgrounds, tone rules |
| `kavanii-support-callcentre/dashboard/src/styles.css`                       | Dark theme and sidebar colours. The website has no dark theme         |

Colours are copied, not linked, so a rebrand on the website has to be repeated here.

## Colour tokens

| Token                   | Light                 | Dark                  | Use                                                                                              |
| ----------------------- | --------------------- | --------------------- | ------------------------------------------------------------------------------------------------ |
| `color-page`            | `#F6F6FB`             | `#10122E`             | App background                                                                                   |
| `color-surface`         | `#FFFFFF`             | `#171A3F`             | Cards, panels, tables                                                                            |
| `color-heading`         | `#191E57`             | `#EEF0FF`             | Headings                                                                                         |
| `color-text`            | `#2E3260`             | `#D5D7EE`             | Body text                                                                                        |
| `color-text-muted`      | `#5E5B70`             | `#A3A6C9`             | Secondary text                                                                                   |
| `color-line`            | `#E3E4EF`             | `#2B2F66`             | Decorative dividers only                                                                         |
| `color-control-border`  | `#8488A6`             | `#6C70A8`             | Input, checkbox and select outlines. Added for this platform (see Accessibility)                 |
| `color-primary`         | `#191E57`             | `#8F96F0`             | Primary buttons. Brand navy would vanish on the dark surface, so dark mode uses a lighter indigo |
| `color-primary-hover`   | `#12164A`             | `#A9AEF5`             | Primary button hover                                                                             |
| `color-on-primary`      | `#FFFFFF`             | `#10122E`             | Text on primary buttons                                                                          |
| `color-primary-subtle`  | `#F1EDFA`             | `#252A6E`             | Hover and selected rows. The dark value is the dashboard's active colour                         |
| `color-accent`          | `#C94A00`             | `#C94A00`             | Main call to action, such as Answer                                                              |
| `color-accent-hover`    | `#A83E00`             | `#A83E00`             | Accent hover                                                                                     |
| `color-on-accent`       | `#FFFFFF`             | `#FFFFFF`             | Text on accent buttons                                                                           |
| `color-accent-text`     | `#B34200`             | `#FF9A5C`             | Orange text                                                                                      |
| `color-brand-orange`    | `#FF6400`             | `#FF6400`             | Logo and decoration only. Never text or controls                                                 |
| `color-lavender`        | `#A18BD6`             | `#A18BD6`             | Decoration                                                                                       |
| `color-focus`           | `#2B6CEB`             | `#6C9BF5`             | Focus ring, 2px with 2px offset                                                                  |
| `color-sidebar`         | `#191E57`             | `#0C0E26`             | Navigation rail                                                                                  |
| `color-sidebar-text`    | `#D5D7EE`             | `#D5D7EE`             | Navigation text                                                                                  |
| `color-sidebar-active`  | `#2B3180`             | `#252A6E`             | Active navigation item                                                                           |
| `color-success` / `-bg` | `#1F7A3E` / `#ECFDF3` | `#6FDD97` / `#123524` | Success status                                                                                   |
| `color-warning` / `-bg` | `#B34200` / `#FFF0E6` | `#F2C35B` / `#3A2C08` | Warning status                                                                                   |
| `color-danger` / `-bg`  | `#B42318` / `#FEF3F2` | `#FF9C92` / `#40170F` | Error status                                                                                     |
| `color-info` / `-bg`    | `#2B3A8F` / `#E7E8F5` | `#AEB6F5` / `#20245C` | Information status                                                                               |

## Type and shape

- **Font:** self-hosted Poppins at 400, 500 and 600 in staff apps, with `system-ui, -apple-system, "Segoe UI", Roboto, Arial, sans-serif` as the fallback. Nothing loads from a font CDN. The messenger widget doesn't bundle the font, to stay small, so it uses Poppins only where the host page provides it.
- **Radius:** 8px for controls, 12px for cards and 999px for status pills. The website's 16px and 28px suit marketing pages, not a dense workspace.
- **Shadows:** `0 2px 8px rgba(25,30,87,.06)` for cards and `0 12px 40px rgba(25,30,87,.09)` for overlays.
- **Logo:** `logo-dark.webp` from the website on light backgrounds, and `kavanii-logo-white.png` from the frontend repo on the sidebar.

## Accessibility

Contrast was calculated for these pairs, against the WCAG 2.2 AA thresholds of 4.5:1 for text and 3:1 for controls.

| Pair                                   | Ratio         |
| -------------------------------------- | ------------- |
| Body text on surface, light / dark     | 12.06 / 11.77 |
| Muted text on page, light / dark       | 6.08 / 7.71   |
| White on accent button                 | 4.71          |
| White on primary button                | 15.39         |
| Orange text on white                   | 5.68          |
| Sidebar text on sidebar (light)        | 10.83         |
| Focus ring on white / sidebar (light)  | 4.72 / 3.26   |
| Control border on white / page, light  | 3.47 / 3.22   |
| Control border on surface / page, dark | 3.60 / 3.94   |

- **Added token:** the brand's strongest border, `#C9CBDC`, reaches only 1.61:1 on white, which fails WCAG 1.4.11 for input outlines. `color-control-border` is the one colour added to the brand set.
- **`#FF6400`:** 2.97:1 on white, so it stays decorative.
- **Status:** always shown with a word or icon, never colour alone.
- **Automated:** `packages/shared/src/tokens.test.ts` checks these pairs and the rest, including status colours, in both themes. Add a row there for any new pairing.

## Tenant branding

Staff apps always use the Kavanii theme. DIG-01 lets each tenant brand its own messenger widget, with Kavanii as the default. The admin console rejects tenant colours that fail AA contrast (NFR-12).
