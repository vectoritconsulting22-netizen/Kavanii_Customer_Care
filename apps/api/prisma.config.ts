import { defineConfig } from 'prisma/config';

// Migrations connect as kavanii_migrator, never as the application role (docs/adr/0003).
export default defineConfig({
  schema: 'prisma/schema.prisma',
  migrations: { path: 'prisma/migrations' },
  datasource: { url: process.env['DATABASE_MIGRATION_URL'] ?? '' },
});
