import { appearances, designs } from '@/lib/preferences';
import { useSession, useUser } from '@/lib/session';
import { useSettings } from '@/lib/settings';

import { Block, Button, Heading, Page, Segments, Txt } from './ui';

export function Account() {
  const { server, signOut } = useSession();
  const user = useUser();
  const { design, setDesign, appearance, setAppearance } = useSettings();
  return (
    <Page tab title="Account">
      <Block gap={2}>
        <Txt size={13} line={18} color="dim">
          Signed in as
        </Txt>
        <Txt size={20} line={27} weight={600}>
          {user?.displayName}
        </Txt>
        <Txt size={14} line={20} color="dim">
          {[user?.userName, user?.email].filter(Boolean).join(', ')}
        </Txt>
        <Txt size={14} line={20} color="dim">
          {`Server: ${server}`}
        </Txt>
      </Block>
      <Block>
        <Heading>Design</Heading>
        <Segments role="radio" label="Design" options={designs} value={design} onChange={setDesign} />
      </Block>
      <Block>
        <Heading>Appearance</Heading>
        <Segments role="radio" label="Appearance" options={appearances} value={appearance} onChange={setAppearance} />
        <Txt size={13} line={19} color="dim">
          System follows the phone. Both settings are kept on this device.
        </Txt>
      </Block>
      <Block>
        <Button plain label="Sign out" onPress={signOut} />
      </Block>
    </Page>
  );
}
