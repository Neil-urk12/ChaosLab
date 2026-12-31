import { useSignInForm } from '@/lib/forms';
import { useSettings } from '@/lib/settings';
import { SignIn as PulseSignIn } from '@/pulse/forms';
import { SignIn as VerdictSignIn } from '@/verdict/forms';

export default function LoginScreen() {
  const { design } = useSettings();
  const form = useSignInForm();
  return design === 'verdict' ? <VerdictSignIn form={form} /> : <PulseSignIn form={form} />;
}
