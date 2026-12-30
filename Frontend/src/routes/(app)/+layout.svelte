<script lang="ts">
  import { afterNavigate, goto } from "$app/navigation";
  import { page } from "$app/state";
  import ConfirmDialog from "$lib/components/ConfirmDialog.svelte";
  import { isServerError } from "$lib/signin";

  let { data, children } = $props();

  const initials = $derived(
    data.me.displayName
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((word) => word[0].toUpperCase())
      .join(""),
  );

  const sections = [
    {
      title: "Workspace",
      links: [
        {
          href: "/",
          label: "Overview",
          icon: '<rect x="4" y="4" width="6" height="6" rx="1.5"/><rect x="14" y="4" width="6" height="6" rx="1.5"/><rect x="4" y="14" width="6" height="6" rx="1.5"/><rect x="14" y="14" width="6" height="6" rx="1.5"/>',
        },
        {
          href: "/projects",
          label: "Projects",
          icon: '<path d="M8 8l-4 4 4 4M16 8l4 4-4 4M13.5 5l-3 14"/>',
        },
      ],
    },
    {
      title: "Manage",
      links: [
        {
          href: "/team",
          label: "Team",
          icon: '<circle cx="9" cy="8" r="3.5"/><path d="M3 20c0-3.5 2.7-6 6-6s6 2.5 6 6M16 4.5a3.5 3.5 0 010 7M21 20c0-3-1.5-5-4-5.7"/>',
        },
      ],
    },
  ];

  const isActive = (href: string) =>
    href === "/"
      ? page.url.pathname === "/"
      : page.url.pathname === href || page.url.pathname.startsWith(`${href}/`);

  // Linked from the user's name and initials rather than listed in the sidebar.
  const account = { href: "/account", label: "Account" };

  const current = $derived(
    [...sections.flatMap((s) => s.links), account].find((l) => isActive(l.href)),
  );

  const badges: Record<string, number> = $derived({
    "/projects": data.overview.projectCount,
  });

  // app.html sets the initial theme before paint; this only flips and remembers it.
  let theme = $state(document.documentElement.dataset.theme ?? "dark");
  function toggleTheme() {
    theme = theme === "light" ? "dark" : "light";
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem("theme", theme);
    } catch {}
  }

  // Only leave once the server has cleared the session: /login has no guard, so going there while the cookie is
  // still valid would look signed out without being so. A 401 means the session had already ended.
  let logoutError = $state<string | null>(null);
  // The message is about the sign-out just tried, so it goes once the user moves to another page.
  afterNavigate(() => (logoutError = null));
  async function logout() {
    logoutError = null;
    // Times out, so a server that never answers gets the message too instead of nothing.
    const res = await fetch("/api/auth/logout", { method: "POST", signal: AbortSignal.timeout(10_000) }).catch(() => null);
    if (res && (res.ok || res.status === 401)) return goto("/login");
    logoutError =
      res && isServerError(res.status)
        ? `Could not sign out. The server hit an error (HTTP ${res.status}). Try again or check its logs.`
        : "Could not sign out. Check your connection and try again.";
  }
</script>

<div
  class="flex min-h-screen bg-canvas font-['Inter_Variable',system-ui,sans-serif] text-slate-100"
>
  <aside
    class="sticky top-0 hidden h-screen w-60 shrink-0 flex-col border-r border-line-faint px-3 py-6 lg:flex"
  >
    <a href="/" class="px-3 text-lg font-bold tracking-tight">Chaos Lab</a>
    <nav aria-label="Main" class="mt-10 space-y-8">
      {#each sections as section (section.title)}
        <div>
          <p
            class="px-3 text-[10px] font-semibold tracking-wider text-slate-500 uppercase"
          >
            {section.title}
          </p>
          <ul class="mt-3 space-y-1">
            {#each section.links as link (link.href)}
              {@const active = isActive(link.href)}
              <li>
                <a
                  href={link.href}
                  aria-current={active ? "page" : undefined}
                  class={[
                    "flex items-center gap-3 rounded-md px-3 py-2 text-[13px]",
                    active
                      ? "bg-accent-tint text-slate-100"
                      : "text-slate-400 hover:bg-field hover:text-slate-200",
                  ]}
                >
                  <svg
                    viewBox="0 0 24 24"
                    class="size-4"
                    fill="none"
                    stroke="currentColor"
                    stroke-width="1.6"
                    stroke-linejoin="round"
                    stroke-linecap="round"
                    aria-hidden="true">{@html link.icon}</svg
                  >
                  {link.label}
                  {#if badges[link.href]}
                    <span
                      class="ml-auto rounded bg-line px-1.5 text-[10px] text-slate-300"
                      >{badges[link.href]}</span
                    >
                  {/if}
                </a>
              </li>
            {/each}
          </ul>
        </div>
      {/each}
    </nav>

    <a
      href={account.href}
      aria-current={isActive(account.href) ? "page" : undefined}
      title="Account and password"
      class={[
        "mt-auto flex items-center gap-3 rounded-lg border border-line px-3 py-3 hover:bg-field",
        isActive(account.href) && "bg-accent-tint",
      ]}
    >
      <span
        class="grid size-8 shrink-0 place-items-center rounded-full bg-accent-tint text-[11px] font-semibold text-accent-ink"
        aria-hidden="true">{initials}</span
      >
      <div class="min-w-0">
        <p class="truncate text-[13px]">{data.me.displayName}</p>
        <p class="truncate text-[11px] text-slate-500">
          {data.me.roles[0] ?? data.me.userName}
        </p>
      </div>
    </a>
  </aside>

  <div class="flex min-w-0 flex-1 flex-col">
    <header
      class="flex h-16 items-center border-b border-line-faint px-4 sm:px-6 lg:px-8"
    >
      <div
        class="mx-auto flex w-full max-w-[110rem] items-center justify-between gap-4"
      >
        <nav
          aria-label="Breadcrumb"
          class="min-w-0 truncate text-[13px] text-slate-500"
        >
          Workspace <span aria-hidden="true">/</span>
          {#if page.data.project}
            <a href={current?.href} class="hover:text-slate-200"
              >{current?.label}</a
            >
            <span aria-hidden="true">/</span>
            <span class="text-slate-200">{page.data.project.name}</span>
          {:else}
            <span class="text-slate-200">{current?.label}</span>
          {/if}
        </nav>
        <div class="flex shrink-0 items-center gap-4">
          <button
            type="button"
            onclick={toggleTheme}
            class="rounded-md p-1.5 text-slate-400 hover:text-slate-100"
            aria-label={theme === "light" ? "Switch to dark theme" : "Switch to light theme"}
            title={theme === "light" ? "Switch to dark theme" : "Switch to light theme"}
          >
            <svg
              viewBox="0 0 24 24"
              class="size-5"
              fill="none"
              stroke="currentColor"
              stroke-width="1.6"
              stroke-linecap="round"
              stroke-linejoin="round"
              aria-hidden="true"
            >
              {#if theme === "light"}
                <path d="M20 14.5A8 8 0 019.5 4a8 8 0 1010.5 10.5z" />
              {:else}
                <circle cx="12" cy="12" r="3.5" /><path
                  d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6l1.4 1.4M17 17l1.4 1.4M5.6 18.4L7 17M17 7l1.4-1.4"
                />
              {/if}
            </svg>
          </button>
          <button
            type="button"
            onclick={logout}
            class="rounded-md p-1.5 text-slate-400 hover:text-slate-100"
            aria-label="Sign out"
          >
            <svg
              viewBox="0 0 24 24"
              class="size-5"
              fill="none"
              stroke="currentColor"
              stroke-width="1.6"
              stroke-linecap="round"
              stroke-linejoin="round"
              aria-hidden="true"
            >
              <path
                d="M14 4H6a1 1 0 00-1 1v14a1 1 0 001 1h8M10 12h10M17 9l3 3-3 3"
              />
            </svg>
          </button>
          <a
            href={account.href}
            class="grid size-8 place-items-center rounded-full bg-accent-tint text-[11px] font-semibold text-accent-ink hover:ring-1 hover:ring-accent"
            aria-label="Account"
            title={data.me.displayName}>{initials}</a
          >
        </div>
      </div>
    </header>

    {#if logoutError}
      <p
        role="alert"
        class="mx-auto mt-4 w-full max-w-[110rem] px-4 text-[13px] text-rose-300 sm:px-6 lg:px-8"
      >
        {logoutError}
      </p>
    {/if}

    <main class="mx-auto w-full max-w-[110rem] px-4 py-8 sm:px-6 lg:px-8 lg:py-10">
      {@render children()}
    </main>
  </div>
</div>

<ConfirmDialog />
