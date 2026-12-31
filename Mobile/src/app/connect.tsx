import { useConnectForm } from '@/lib/forms';
import { useSettings } from '@/lib/settings';
import { Connect as PulseConnect } from '@/pulse/forms';
import { Connect as VerdictConnect } from '@/verdict/forms';

// The first screen on a new device: where the ChaosLab backend is.
export default function ConnectScreen() {
  const { design } = useSettings();
  const form = useConnectForm();
  return design === 'verdict' ? <VerdictConnect form={form} /> : <PulseConnect form={form} />;
}
