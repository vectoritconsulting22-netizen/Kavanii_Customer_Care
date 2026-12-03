import type { Me } from '../api';
import { PageHeader } from './coreUi';
import { BrandTab } from './marketingBrand';
import { GrowthSettingsTab } from './marketingSettings';

/**
 * Admin → Settings. Connections: every connection the Back Office needs, saved encrypted on the server.
 * Brand & product: the approved facts about Kavanii that marketing AI is grounded in (#/settings/brand).
 */
export function SettingsPage({ me, subPath }: { me: Me; subPath: string }) {
  const tab = subPath.split('/')[0] === 'brand' ? 'brand' : 'connections';
  return (
    <>
      <PageHeader
        title="Settings"
        sub={
          tab === 'brand'
            ? 'What Kavanii offers, who it’s for and what may be claimed. Marketing AI writes from this.'
            : 'Connect OpenAI, the website (GitHub), Twilio, email, the support mailbox, Google and Google Ads.'
        }
      />
      <nav aria-label="Settings" className="tabs">
        <a href="#/settings" aria-current={tab === 'connections' ? 'page' : undefined}>
          Connections
        </a>
        <a href="#/settings/brand" aria-current={tab === 'brand' ? 'page' : undefined}>
          Brand &amp; product
        </a>
      </nav>
      {tab === 'brand' ? <BrandTab me={me} /> : <GrowthSettingsTab />}
    </>
  );
}
