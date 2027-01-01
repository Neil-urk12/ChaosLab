import { useSettings } from '@/lib/settings';
import { Account as PulseAccount } from '@/pulse/account';
import { Account as VerdictAccount } from '@/verdict/account';

export default function AccountScreen() {
  return useSettings().design === 'verdict' ? <VerdictAccount /> : <PulseAccount />;
}
