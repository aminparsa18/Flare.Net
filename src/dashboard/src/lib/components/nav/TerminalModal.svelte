<script lang="ts">
	// A flare.cli-*styled* command surface over this dashboard's own APIs - not a real
	// shell, no process execution, no host access. Every command in #lib/terminal
	// reaches an already-authenticated dashboard API the same way clicking around the
	// UI would; see #lib/terminal/registry.ts for how new commands slot in.
	//
	// Self-contained trigger + Dialog in one component (same shape as
	// PatternsModal.svelte), not the lifted-state pattern AppNav/CommandPalette use for
	// commandPaletteOpen - nothing else needs to open this modal.
	//
	// Styled to actually read as a terminal window rather than a form dialog: a fixed
	// dark palette (deliberately not following the app's own light/dark mode - real
	// terminal emulators don't either), a titlebar with traffic-light dots, and the
	// prompt/input pinned at the bottom outside the scrolling output rather than boxed
	// separately below it.
	import { tick, onDestroy } from 'svelte';
	import * as Dialog from '#lib/components/ui/dialog/index.ts';
	import { Button } from '#lib/components/ui/button/index.ts';
	import TerminalIcon from '@lucide/svelte/icons/terminal';
	import { resolveCommand, parseCommandLine } from '#lib/terminal/registry.ts';
	import type { TerminalHandle, TerminalLine, TerminalLineKind } from '#lib/terminal/types.ts';
	import * as m from '#lib/paraglide/messages.js';
	import { docsUrl } from '#lib/docs-url.ts';

	let open = $state(false);
	let lines = $state<TerminalLine[]>([]);
	let inputValue = $state('');
	let running = $state(false);
	let outputEl: HTMLDivElement | null = null;
	let inputEl: HTMLInputElement | null = $state(null);

	// Green traffic-light dot's job (macOS convention: red = close, yellow = decorative
	// here - no real "minimize" for a dialog - green = maximize/zoom). Toggles the
	// Dialog.Content sizing classes below rather than a separate fullscreen component -
	// same dialog, just resized. Not reset on close, unlike `lines`/`recall` - a
	// maximized-or-not preference is worth keeping across reopens in the same session,
	// unlike scrollback (which PatternsModal-style "fetch fresh every open" already
	// clears on purpose).
	let maximized = $state(false);
	const contentClass = $derived(
		maximized
			? 'flex h-[85vh] w-[95vw] max-w-[calc(100%-2rem)] flex-col gap-0 overflow-hidden rounded-lg border border-neutral-800 bg-neutral-950 p-0 text-neutral-200 ring-0 sm:max-w-[80rem]'
			: 'flex h-[28rem] w-full flex-col gap-0 overflow-hidden rounded-lg border border-neutral-800 bg-neutral-950 p-0 text-neutral-200 ring-0 sm:max-w-2xl'
	);

	// Shown only while `lines` is empty (before the first command) - a first-run
	// hint, not a command list (that's `help`'s job). Clicking one fills the input
	// rather than submitting immediately, so it's a starting point to edit, not a
	// surprise action.
	const EXAMPLES = ['tail', 'tail -l error', 'traces', 'metrics', 'help'];

	function useExample(example: string): void {
		inputValue = example;
		inputEl?.focus();
	}

	// Recall buffer for Up/Down arrow, separate from `lines` (which holds rendered
	// output, not just submitted commands).
	let recall = $state<string[]>([]);
	let recallIndex = $state<number | null>(null);

	// Not $state - nothing renders based on the handle itself, only on `running`.
	let activeHandle: TerminalHandle | null = null;

	function write(text: string, kind: TerminalLineKind = 'output'): void {
		lines.push({ kind, text });
		void tick().then(() => outputEl?.scrollTo({ top: outputEl.scrollHeight }));
	}

	function lineClass(kind: TerminalLineKind): string {
		switch (kind) {
			case 'error':
				return 'text-red-400';
			case 'input':
				return 'text-neutral-400';
			case 'info':
				return 'text-neutral-500';
			default:
				return 'text-neutral-100';
		}
	}

	function stopActive(): void {
		activeHandle?.cancel();
		activeHandle = null;
		running = false;
	}

	function submit(): void {
		const raw = inputValue;
		inputValue = '';
		if (raw.trim().length === 0) return;

		recall.push(raw);
		recallIndex = null;
		write(`flare> ${raw}`, 'input');

		// Only one streaming command runs at a time - starting a new one cancels
		// whatever was already running, same expectation a real terminal sets.
		stopActive();

		const [name, ...args] = parseCommandLine(raw);
		if (name === undefined) return;

		if (name.toLowerCase() === 'clear') {
			lines = [];
			return;
		}

		const command = resolveCommand(name);
		if (!command) {
			write(m.terminalModal_commandNotFound({ name, help: 'help' }), 'error');
			return;
		}

		const result = command.run(args, { writeLine: write });
		if (result && typeof (result as TerminalHandle).cancel === 'function') {
			activeHandle = result as TerminalHandle;
			running = true;
		}
	}

	function handleKeydown(e: KeyboardEvent): void {
		if (e.ctrlKey && e.key.toLowerCase() === 'c') {
			e.preventDefault();
			if (running) {
				write('^C', 'info');
				stopActive();
			}
			return;
		}
		if (e.key === 'Enter') {
			submit();
			return;
		}
		if (e.key === 'ArrowUp') {
			e.preventDefault();
			if (recall.length === 0) return;
			recallIndex = recallIndex === null ? recall.length - 1 : Math.max(0, recallIndex - 1);
			inputValue = recall[recallIndex];
			return;
		}
		if (e.key === 'ArrowDown') {
			e.preventDefault();
			if (recallIndex === null) return;
			const next = recallIndex + 1;
			if (next >= recall.length) {
				recallIndex = null;
				inputValue = '';
			} else {
				recallIndex = next;
				inputValue = recall[next];
			}
		}
	}

	// Closing the modal must not leave a `tail` WebSocket running in the background -
	// same cleanup discipline any connectLiveTail() caller needs. Also resets the
	// visible history, mirroring PatternsModal's "fetch fresh every open" pattern:
	// cheap, and there's no reason a closed-and-reopened terminal should look stale.
	$effect(() => {
		if (!open) {
			stopActive();
			lines = [];
			recall = [];
			recallIndex = null;
		}
	});

	// bits-ui's own focus-on-open behavior (focus-scope's onOpenAutoFocus) would
	// otherwise land focus on Dialog.Content itself, not our input - preventDefault
	// and focus the input directly instead. This is the dedicated hook for it, unlike
	// an `$effect`+tick() racing against bits-ui's own post-mount focus handling.
	function focusInputOnOpen(e: Event): void {
		e.preventDefault();
		inputEl?.focus();
	}

	onDestroy(stopActive);
</script>

<Dialog.Root bind:open>
	<Dialog.Trigger>
		{#snippet child({ props })}
			<Button {...props} variant="outline" size="icon-sm" title={m.terminalModal_triggerTitle()} class="ml-3 cursor-pointer">
				<TerminalIcon />
			</Button>
		{/snippet}
	</Dialog.Trigger>
	<Dialog.Content showCloseButton={false} onOpenAutoFocus={focusInputOnOpen} class={contentClass}>
		<div class="flex shrink-0 items-center gap-2 border-b border-neutral-800 bg-neutral-900/60 px-3 py-2">
			<Dialog.Close class="group inline-flex cursor-pointer items-center" aria-label={m.terminalModal_closeLabel()}>
				<span class="block size-2.5 rounded-full bg-red-500/90 transition-colors group-hover:bg-red-400"></span>
			</Dialog.Close>
			<span class="size-2.5 rounded-full bg-yellow-500/70"></span>
			<button
				type="button"
				onclick={() => (maximized = !maximized)}
				class="group inline-flex cursor-pointer items-center"
				aria-label={maximized ? m.terminalModal_restoreLabel() : m.terminalModal_maximizeLabel()}
				title={maximized ? m.terminalModal_restoreTitle() : m.terminalModal_maximizeTitle()}
			>
				<span class="block size-2.5 rounded-full bg-green-500/70 transition-colors group-hover:bg-green-400"></span>
			</button>
			<Dialog.Title class="flex-1 truncate text-center font-mono text-[0.7rem] font-normal text-neutral-500">
				{m.terminalModal_dialogTitle()}
			</Dialog.Title>
			<span class="w-[46px]" aria-hidden="true"></span>
		</div>
		<div bind:this={outputEl} class="flex-1 overflow-y-auto px-3 py-2 font-mono text-xs leading-relaxed">
			{#if lines.length === 0}
				<div class="space-y-2 text-neutral-500">
					<p>{m.terminalModal_tryHint()}</p>
					<div>
						{#each EXAMPLES as example (example)}
							<button
								type="button"
								class="block w-full text-left text-neutral-400 hover:text-neutral-100"
								onclick={() => useExample(example)}
							>
								<span class="text-emerald-500">flare&gt;</span>
								{example}
							</button>
						{/each}
					</div>
					<p>{@html m.terminalModal_helpHint({ help: '<span class="text-neutral-300">help</span>' })}</p>
				</div>
			{/if}
			{#each lines as line, i (i)}
				<div class="{lineClass(line.kind)} whitespace-pre-wrap break-words">{line.text}</div>
			{/each}
			<!-- The live prompt is the buffer's last row, not a separately-boxed field below
			     it - same structure a real terminal (and e.g. svelte-terminal) uses: input and
			     scrollback share one flow, so it reads as one continuous surface. -->
			<div class="flex items-center gap-1.5">
				<span class="shrink-0 text-emerald-500">flare&gt;</span>
				<input
					bind:this={inputEl}
					bind:value={inputValue}
					onkeydown={handleKeydown}
					placeholder={running ? m.terminalModal_runningPlaceholder() : ''}
					class="flex-1 bg-transparent font-mono text-xs text-neutral-100 outline-none placeholder:text-neutral-600"
					autocomplete="off"
					spellcheck="false"
				/>
			</div>
		</div>
		<div class="shrink-0 border-t border-neutral-800 bg-neutral-900/60 px-3 py-1.5 text-center font-mono text-[0.7rem]">
			<a
				href={docsUrl('how-to/deploy/run-with-cli')}
				target="_blank"
				rel="noopener noreferrer"
				class="text-neutral-500 hover:text-neutral-300"
			>
				{m.terminalModal_tryCliLink()}
			</a>
		</div>
	</Dialog.Content>
</Dialog.Root>
