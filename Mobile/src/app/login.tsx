import { useSignInForm } from '@/lib/forms';
import { SignIn } from '@/pulse/forms';

export default function LoginScreen() {
  return <SignIn form={useSignInForm()} />;
}
