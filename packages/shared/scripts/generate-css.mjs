// Generates the theme stylesheets from dist/tokens.js, so tokens.ts is the only place colours are defined.
import { writeFileSync } from 'node:fs';
import { colorTokens, shapeTokens } from '../dist/tokens.js';

const colours = Object.entries(colorTokens);
const decl = (theme) => colours.map(([k, v]) => `  --color-${k}: ${v[theme]};`).join('\n');
const shape = Object.entries(shapeTokens)
  .map(([k, v]) => `  --${k}: ${v};`)
  .join('\n');

const themeCss = (root, systemDark, explicitDark) => `${root} {
  color-scheme: light;
${decl('light')}
${shape}
}
@media (prefers-color-scheme: dark) {
  ${systemDark} {
    color-scheme: dark;
${decl('dark')}
  }
}
${explicitDark} {
  color-scheme: dark;
${decl('dark')}
}
`;

writeFileSync(
  'dist/theme.css',
  themeCss(':root', ':root:not([data-theme="light"])', ':root[data-theme="dark"]'),
);
writeFileSync(
  'dist/theme.widget.css',
  themeCss(':host', ':host(:not([data-theme="light"]))', ':host([data-theme="dark"])'),
);
// Tailwind utilities read the variables above; "reference" stops Tailwind emitting its own values.
writeFileSync(
  'dist/tailwind-theme.css',
  `@theme reference {\n${colours.map(([k, v]) => `  --color-${k}: ${v.light};`).join('\n')}\n}\n`,
);
