import { PageHeader } from './coreUi';
import { GrowthSettingsTab } from './marketingSettings';

/** Admin → Settings: every connection the Back Office needs, saved encrypted on the server. */
export function SettingsPage() {
  return (
    <>
      <PageHeader
        title="Settings"
        sub="Connect OpenAI, the website (GitHub), Twilio, email, the support mailbox, Google and Google Ads."
      />
      <GrowthSettingsTab />
    </>
  );
}
