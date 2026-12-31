import { useConnectForm } from '@/lib/forms';
import { Connect } from '@/pulse/forms';

// The first screen on a new device: where the ChaosLab backend is.
export default function ConnectScreen() {
  return <Connect form={useConnectForm()} />;
}
