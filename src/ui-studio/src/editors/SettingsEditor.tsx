import {
  ActionIcon, Alert, Anchor, Badge, Box, Button, Code, Collapse, Divider, Group, Loader, ScrollArea, Select, Stack,
  Table, Tabs, Text, TextInput, Tooltip, UnstyledButton,
} from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { notifications } from '@mantine/notifications'
import * as monaco from 'monaco-editor'
import {
  IconAlertCircle, IconAlertTriangle, IconCheck, IconChevronDown, IconChevronRight, IconCode, IconDeviceFloppy,
  IconEye, IconEyeOff, IconKey, IconPlus, IconRefresh, IconSearch, IconServer, IconSparkles, IconTrash, IconVariable,
  IconX,
} from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { api, ApiError } from '../api/client'
import type {
  AiConfig, AiModels, AiProviderName, ProviderTypeDescriptor, SaveAiConfig, SaveSystemSettings,
  SystemProvider, SystemSettings, SystemVariable,
} from '../api/types'
import { MonacoEditor } from './MonacoEditor'
import { useMonacoTheme } from './monacoSetup'
import { TabCount } from './EditorShell'
import {
  BrowseProviderControl, ProviderSettingsFields, ProviderTypeIcon, ProviderTypeSelect,
  TestProviderControl, descriptorFor, providerFingerprint, useProviderTypes,
} from './providerMeta'

/**
 * Settings editor — opens as a tab. Two sub-tabs:
 *
 *  - **Variable providers** — system-scope provider configs persisted to
 *    `$TAP_SYSTEM_DIR/system.json`. The built-in `system` provider is hidden; users can
 *    add any of the host's known provider types (env / file / azkv / …).
 *  - **System variables** — flat name/value entries exposed through the implicit `system`
 *    provider. Per-variable `secret` toggle marks the value sensitive; secret values are
 *    redacted on read and round-tripped blank on save (empty + secret = keep as-is).
 */
export function SettingsEditor() {
  const [data, setData] = useState<SystemSettings | null>(null)
  const [defaultProvider, setDefaultProvider] = useState<string | null>(null)
  const [providers, setProviders] = useState<DraftProvider[]>([])
  const [variables, setVariables] = useState<DraftVariable[]>([])
  const [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const { types: providerTypes } = useProviderTypes()

  const load = async () => {
    setLoading(true); setError(null)
    try {
      const s = await api.systemSettings()
      setData(s)
      setDefaultProvider(s.defaultVariableProvider)
      setProviders(s.variableProviders.map(toDraftProvider))
      setVariables(s.variables.map(toDraftVariable))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : String(e))
    } finally { setLoading(false) }
  }

  useEffect(() => { void load() }, [])

  const dirty = useMemo(() => {
    if (!data) return false
    const cleanedProviders = providers.map(({ id: _id, ...p }) => ({
      name: p.name.trim(),
      type: p.type,
      settings: p.settings,
    }))
    const cleanedVariables = variables
      .filter((v) => v.name.trim())
      .map((v) => ({ name: v.name.trim(), value: v.value, secret: v.secret }))
    return JSON.stringify({
      defaultVariableProvider: defaultProvider,
      variableProviders: cleanedProviders,
      variables: cleanedVariables,
    }) !== JSON.stringify({
      defaultVariableProvider: data.defaultVariableProvider,
      variableProviders: data.variableProviders.map((p) => ({ name: p.name, type: p.type, settings: p.settings })),
      variables: data.variables.map((v) => ({ name: v.name, value: v.value, secret: v.secret })),
    })
  }, [data, defaultProvider, providers, variables])

  async function save() {
    // A provider without a name would be silently dropped by the server — surface it
    // instead of letting the card vanish on the post-save reload.
    if (providers.some((p) => !p.name.trim())) {
      setError('Every provider needs a name — fill in the empty Name field before saving.')
      return
    }
    setBusy(true); setError(null)
    try {
      const body: SaveSystemSettings = {
        defaultVariableProvider: defaultProvider,
        variableProviders: providers
          .map<SystemProvider>((p) => ({
            name: p.name.trim(),
            type: p.type,
            settings: p.settings,
          })),
        variables: variables
          .filter((v) => v.name.trim())
          .map<SystemVariable>((v) => ({ name: v.name.trim(), value: v.value, secret: v.secret })),
      }
      await api.saveSystemSettings(body)
      notifications.show({ color: 'teal', title: 'Saved', message: 'System settings updated.' })
      await load()
    } catch (e) {
      const msg = e instanceof ApiError ? e.message : String(e)
      setError(msg)
      notifications.show({ color: 'red', title: 'Save failed', message: msg })
    } finally { setBusy(false) }
  }

  if (loading) {
    return (
      <Stack align="center" justify="center" h="100%" gap="xs">
        <Loader />
        <Text size="sm" c="dimmed">Loading settings…</Text>
      </Stack>
    )
  }
  if (!data) {
    return (
      <Stack align="center" justify="center" h="100%" gap="xs" p="md">
        <Alert color="red" icon={<IconAlertCircle size={16} />}>{error ?? 'Failed to load settings.'}</Alert>
        <Button variant="default" leftSection={<IconRefresh size={14} />} onClick={() => void load()}>Retry</Button>
      </Stack>
    )
  }

  return (
    <Box h="100%" style={{ display: 'flex', flexDirection: 'column' }}>
      <Group justify="space-between" align="center" p="md" pb="xs">
        <Stack gap={0}>
          <Group gap="xs">
            <Text fw={600} size="lg">Settings</Text>
            <Tooltip label={data.systemDir} withArrow>
              <Code fz="xs">{shortenHome(data.systemDir)}/system.json</Code>
            </Tooltip>
          </Group>
          <Text c="dimmed" size="xs">
            User-level configuration. Set <Code fz="xs">TAP_SYSTEM_DIR</Code> to override the location.
          </Text>
        </Stack>
        <Group gap="xs">
          <Button
            variant="default"
            leftSection={<IconRefresh size={14} />}
            onClick={() => void load()}
            disabled={busy}
          >
            Reload
          </Button>
          <Button
            leftSection={<IconDeviceFloppy size={14} />}
            onClick={() => void save()}
            loading={busy}
            disabled={!dirty}
          >
            Save
          </Button>
        </Group>
      </Group>

      {error && (
        <Box px="md" pb="xs">
          <Alert color="red" icon={<IconAlertCircle size={14} />}>{error}</Alert>
        </Box>
      )}

      <Tabs defaultValue="providers" keepMounted={false} style={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' }}>
        <Tabs.List px="md">
          <Tabs.Tab value="providers" leftSection={<IconServer size={14} />}>
            Variable providers <TabCount count={providers.length} />
          </Tabs.Tab>
          <Tabs.Tab value="variables" leftSection={<IconVariable size={14} />}>
            System variables <TabCount count={variables.filter((v) => v.name.trim()).length} />
          </Tabs.Tab>
          <Tabs.Tab value="ai" leftSection={<IconSparkles size={14} />}>
            AI assistant
          </Tabs.Tab>
          <Tabs.Tab value="source" leftSection={<IconCode size={14} />}>
            Source
          </Tabs.Tab>
        </Tabs.List>

        <Tabs.Panel value="providers" style={{ flex: 1, minHeight: 0 }}>
          <ScrollArea h="100%" type="auto">
            <Box p="md">
              <ProvidersTab
                providers={providers}
                saved={data.variableProviders}
                types={providerTypes}
                defaultProvider={defaultProvider}
                onDefaultProviderChange={setDefaultProvider}
                onChange={setProviders}
              />
            </Box>
          </ScrollArea>
        </Tabs.Panel>

        <Tabs.Panel value="variables" style={{ flex: 1, minHeight: 0 }}>
          <ScrollArea h="100%" type="auto">
            <Box p="md">
              <VariablesTab variables={variables} onChange={setVariables} />
            </Box>
          </ScrollArea>
        </Tabs.Panel>

        <Tabs.Panel value="ai" style={{ flex: 1, minHeight: 0 }}>
          <ScrollArea h="100%" type="auto">
            <Box p="md">
              <AiSettingsTab />
            </Box>
          </ScrollArea>
        </Tabs.Panel>

        <Tabs.Panel value="source" style={{ flex: 1, minHeight: 0 }}>
          <Box p="md" h="100%">
            <SourceJsonTab
              defaultProvider={defaultProvider}
              providers={providers}
              variables={variables}
              systemDir={data.systemDir}
              onSaved={() => void load()}
            />
          </Box>
        </Tabs.Panel>
      </Tabs>
    </Box>
  )
}

// ----------- Variable providers tab ---------------------------------------------------

interface DraftProvider {
  id: string
  name: string
  type: string
  settings: Record<string, string | null>
}

function toDraftProvider(p: SystemProvider): DraftProvider {
  return {
    id: nextId(),
    name: p.name,
    type: p.type,
    settings: { ...p.settings },
  }
}

/** First free name derived from the type: `azkv`, then `azkv-2`, `azkv-3`, … The implicit
 *  `system` name stays reserved. */
function uniqueProviderName(type: string, existing: DraftProvider[]): string {
  const taken = new Set(existing.map((p) => p.name.trim().toLowerCase()))
  taken.add('system')
  if (!taken.has(type.toLowerCase())) return type
  for (let i = 2; i < 100; i++) {
    const candidate = `${type}-${i}`
    if (!taken.has(candidate)) return candidate
  }
  return `${type}-${Date.now()}`
}

function ProvidersTab({
  providers, saved, types, defaultProvider, onDefaultProviderChange, onChange,
}: {
  providers: DraftProvider[]
  /** Providers as `system.json` holds them — what Browse and Manage would actually read. */
  saved: readonly SystemProvider[]
  types: ProviderTypeDescriptor[]
  defaultProvider: string | null
  onDefaultProviderChange: (next: string | null) => void
  onChange: (next: DraftProvider[]) => void
}) {
  // Only ReadWrite-ish providers (anything the user has defined here) are valid defaults.
  // The implicit `system` provider is always a ReadWrite candidate; expose it explicitly so
  // users can pick it without typing.
  const defaultOptions = useMemo(() => {
    const names = new Set<string>()
    const out: { value: string; label: string }[] = [{ value: 'system', label: 'system (built-in)' }]
    names.add('system')
    for (const p of providers) {
      const name = p.name.trim()
      if (!name || names.has(name)) continue
      names.add(name)
      out.push({ value: name, label: name })
    }
    return out
  }, [providers])

  // Cards render collapsed (one summary row each); the set tracks which are expanded.
  // Newly added providers open expanded so their settings are right there to fill in.
  const [expandedIds, setExpandedIds] = useState<ReadonlySet<string>>(new Set())
  const toggle = (id: string) => setExpandedIds((cur) => {
    const next = new Set(cur)
    if (next.has(id)) next.delete(id); else next.add(id)
    return next
  })

  // Browse and Manage read a provider from `system.json`, so a card the draft has changed —
  // a new one, a rename, different settings — has nothing there to look at until saved.
  const savedFingerprints = useMemo(() => new Set(saved.map(providerFingerprint)), [saved])

  const update = (id: string, patch: Partial<DraftProvider>) =>
    onChange(providers.map((p) => (p.id === id ? { ...p, ...patch } : p)))
  const remove = (id: string) => onChange(providers.filter((p) => p.id !== id))
  // New cards get a usable name right away (azkv, azkv-2, …) — an empty name would be
  // dropped on save, which reads as "my provider disappeared".
  const add = (type: string) => {
    const draft: DraftProvider = { id: nextId(), name: uniqueProviderName(type, providers), type, settings: {} }
    onChange([...providers, draft])
    setExpandedIds((cur) => new Set(cur).add(draft.id))
  }

  return (
    <Stack gap="md">
      <Group gap="xs" align="flex-end" wrap="nowrap">
        <Select
          label="Default variable provider"
          description="Used when a write doesn't name a target. Workspace-level defaults shadow this."
          placeholder="(none — first writable provider wins)"
          data={defaultOptions}
          value={defaultProvider}
          onChange={onDefaultProviderChange}
          clearable
          w={320}
        />
      </Group>

      {providers.length === 0 && (
        <Alert color="gray" variant="light" icon={<IconServer size={14} />}>
          No system-scope variable providers configured. Add one to make its variables
          available to every workspace. Workspace-level providers in <Code fz="xs">workspace.tap</Code> always
          shadow same-named system providers.
        </Alert>
      )}

      {providers.map((p) => (
        <ProviderCard
          key={p.id}
          provider={p}
          types={types}
          isDefault={defaultProvider !== null && p.name.trim() === defaultProvider}
          expanded={expandedIds.has(p.id)}
          unsaved={!savedFingerprints.has(providerFingerprint(p))}
          onToggle={() => toggle(p.id)}
          onChange={(patch) => update(p.id, patch)}
          onRemove={() => remove(p.id)}
        />
      ))}

      <Group>
        <ProviderTypeSelect
          types={types}
          value={null}
          onChange={(t) => t && add(t)}
          placeholder="+ Add provider…"
          w={360}
        />
      </Group>
    </Stack>
  )
}

function ProviderCard({
  provider, types, isDefault, expanded, unsaved, onToggle, onChange, onRemove,
}: {
  provider: DraftProvider
  types: ProviderTypeDescriptor[]
  isDefault: boolean
  expanded: boolean
  /** This card differs from what `system.json` holds — Browse would read the wrong thing. */
  unsaved: boolean
  onToggle: () => void
  onChange: (patch: Partial<DraftProvider>) => void
  onRemove: () => void
}) {
  const descriptor = descriptorFor(types, provider.type)
  // Collapsed rows still say which instance this is: surface the first filled
  // non-secret setting (azkv → the vault name) next to the type.
  const summary = descriptor?.fields
    .find((f) => f.kind === 'text' && (provider.settings[f.key] ?? '').trim() !== '')
  const summaryValue = summary ? provider.settings[summary.key] : null

  return (
    <Box
      style={{
        border: '1px solid var(--mantine-color-default-border)',
        borderRadius: 6,
        background: 'var(--mantine-color-default-hover)',
      }}
    >
      <Group justify="space-between" wrap="nowrap" p="sm">
        <UnstyledButton
          onClick={onToggle}
          style={{ flex: 1, minWidth: 0 }}
          aria-expanded={expanded}
          aria-label={`${expanded ? 'Collapse' : 'Expand'} provider ${provider.name || '(unnamed)'}`}
        >
          <Group gap="xs" wrap="nowrap">
            {expanded ? <IconChevronDown size={16} /> : <IconChevronRight size={16} />}
            <ProviderTypeIcon icon={descriptor?.icon} size={16} />
            {provider.name.trim() === '' ? (
              <Text size="sm" c="red" fs="italic">(unnamed)</Text>
            ) : (
              <Text size="sm" fw={600} ff="var(--mono)">{provider.name}</Text>
            )}
            <Text size="sm" c="dimmed">{descriptor?.displayName ?? provider.type}</Text>
            {summaryValue && (
              <Text size="xs" c="dimmed" ff="var(--mono)" truncate>· {summaryValue}</Text>
            )}
            {descriptor && (
              <Badge size="xs" variant="light" color={descriptor.mode === 'readwrite' ? 'green' : 'gray'}>
                {descriptor.mode === 'readwrite' ? 'read/write' : 'read-only'}
              </Badge>
            )}
            {isDefault && (
              <Tooltip label="Selected as the system default writable provider." withArrow>
                <Badge size="xs" variant="light" color="tap">default</Badge>
              </Tooltip>
            )}
          </Group>
        </UnstyledButton>
        <Group gap="xs" wrap="nowrap">
          <TestProviderControl
            name={provider.name.trim() || null}
            type={provider.type}
            settings={provider.settings}
          />
          {provider.name.trim() && (
            <BrowseProviderControl
              providerName={provider.name.trim()}
              writable={descriptor?.mode === 'readwrite'}
              unsaved={unsaved}
            />
          )}
          <Tooltip label="Remove provider" withArrow>
            <ActionIcon
              variant="subtle"
              color="red"
              onClick={onRemove}
              aria-label="Remove provider"
            >
              <IconTrash size={16} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </Group>

      <Collapse expanded={expanded}>
        <Stack gap="xs" px="md" pb="md">
          <Group gap="xs" align="flex-start" wrap="nowrap">
            <TextInput
              label="Name"
              leftSection={<ProviderTypeIcon icon={descriptor?.icon} size={14} />}
              value={provider.name}
              onChange={(e) => onChange({ name: e.currentTarget.value })}
              placeholder="my-provider"
              required
              error={provider.name.trim() === '' ? 'Name is required' : undefined}
              w={220}
              styles={{ input: { fontFamily: 'var(--mono)' } }}
            />
            <ProviderTypeSelect
              types={types}
              label="Type"
              value={provider.type}
              onChange={(v) => v && onChange({ type: v })}
              w={220}
            />
          </Group>
          <ProviderSettingsFields
            descriptor={descriptor}
            settings={provider.settings}
            onChange={(settings) => onChange({ settings })}
            providerName={provider.name || null}
            size="xs"
          />
        </Stack>
      </Collapse>
    </Box>
  )
}

// ----------- System variables tab -----------------------------------------------------

interface DraftVariable { id: string; name: string; value: string; secret: boolean }

function toDraftVariable(v: SystemVariable): DraftVariable {
  return { id: nextId(), name: v.name, value: v.value, secret: v.secret }
}

function VariablesTab({
  variables, onChange,
}: {
  variables: DraftVariable[]
  onChange: (next: DraftVariable[]) => void
}) {
  function patch(id: string, p: Partial<DraftVariable>) {
    onChange(variables.map((v) => (v.id === id ? { ...v, ...p } : v)))
  }
  function remove(id: string) { onChange(variables.filter((v) => v.id !== id)) }
  function add() {
    onChange([...variables, { id: nextId(), name: '', value: '', secret: false }])
  }

  return (
    <Stack gap="sm">
      <Alert color="gray" variant="light" icon={<IconKey size={14} />}>
        Variables here are exposed through the built-in <Code fz="xs">system</Code> provider —
        reference them as <Code fz="xs">{'{{system:NAME}}'}</Code> (or just <Code fz="xs">{'{{NAME}}'}</Code> if
        no other provider has it). Secret values are blanked when read back; leave the
        value empty on a secret row to keep the stored value.
      </Alert>

      {variables.length === 0 && (
        <Text size="sm" c="dimmed" ta="center" py="md">No system variables yet — add one below.</Text>
      )}

      {variables.length > 0 && (
        <Table verticalSpacing={4} horizontalSpacing="xs" withRowBorders={false}>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Name</Table.Th>
              <Table.Th>Value</Table.Th>
              <Table.Th style={{ width: 40 }}>Secret</Table.Th>
              <Table.Th style={{ width: 40 }} />
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {variables.map((v) => (
              <Table.Tr key={v.id}>
                <Table.Td style={{ width: '30%' }}>
                  <TextInput
                    size="xs"
                    value={v.name}
                    placeholder="NAME"
                    onChange={(e) => patch(v.id, { name: e.currentTarget.value })}
                    styles={{ input: { fontFamily: 'var(--mono)' } }}
                  />
                </Table.Td>
                <Table.Td>
                  <TextInput
                    size="xs"
                    type={v.secret ? 'password' : 'text'}
                    value={v.value}
                    placeholder={v.secret ? '(secret — leave blank to keep stored)' : 'value'}
                    onChange={(e) => patch(v.id, { value: e.currentTarget.value })}
                    styles={{ input: { fontFamily: 'var(--mono)' } }}
                  />
                </Table.Td>
                <Table.Td>
                  <Tooltip label={v.secret ? 'Mark as plain text' : 'Mark as secret'} withArrow>
                    <ActionIcon
                      variant="subtle"
                      color={v.secret ? 'yellow' : 'gray'}
                      size="sm"
                      onClick={() => patch(v.id, { secret: !v.secret })}
                      aria-label="Toggle secret"
                    >
                      {v.secret ? <IconEyeOff size={14} /> : <IconEye size={14} />}
                    </ActionIcon>
                  </Tooltip>
                </Table.Td>
                <Table.Td>
                  <ActionIcon
                    variant="subtle"
                    color="red"
                    size="sm"
                    onClick={() => remove(v.id)}
                    aria-label="Remove variable"
                  >
                    <IconX size={14} />
                  </ActionIcon>
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      )}

      <Group>
        <Button
          variant="default"
          size="sm"
          leftSection={<IconPlus size={14} />}
          onClick={add}
        >
          Add variable
        </Button>
      </Group>
    </Stack>
  )
}

// ----------- Source tab ---------------------------------------------------------------

/**
 * Raw-JSON view of `system.json`, edited in Monaco. The displayed JSON is the same
 * `{providers, variables}` payload the structured PUT accepts — secrets are already
 * masked (`***`) by the server, and the back-end's mask-roundtrip preserves stored
 * secret values when the user saves without retyping them.
 *
 * Note: this Source tab snapshots from the in-memory drafts (so unsaved structured
 * edits show through), not from the on-disk file. That mirrors how the structured
 * tabs work — switching back and forth doesn't lose pending edits in either direction.
 * Switching tabs without saving still discards Source-tab edits because
 * <c>keepMounted=false</c> tears the panel down.
 */
function SourceJsonTab({
  defaultProvider, providers, variables, systemDir, onSaved,
}: {
  defaultProvider: string | null
  providers: DraftProvider[]
  variables: DraftVariable[]
  systemDir: string
  onSaved: () => void
}) {
  const monacoTheme = useMonacoTheme()
  const editorRef = useRef<monaco.editor.IStandaloneCodeEditor | null>(null)
  const saveRef = useRef<() => void>(() => {})

  const snapshot = useMemo(() => {
    const payload: SaveSystemSettings = {
      defaultVariableProvider: defaultProvider,
      variableProviders: providers
        .filter((p) => p.name.trim() && p.type)
        .map((p) => ({
          name: p.name.trim(),
          type: p.type,
          settings: p.settings,
        })),
      variables: variables
        .filter((v) => v.name.trim())
        .map((v) => ({ name: v.name.trim(), value: v.value, secret: v.secret })),
    }
    return JSON.stringify(payload, null, 2)
  }, [defaultProvider, providers, variables])

  const [draft, setDraft] = useState(snapshot)
  const [saving, setSaving] = useState(false)
  const [parseError, setParseError] = useState<string | null>(null)
  const [saveError, setSaveError] = useState<string | null>(null)

  // Re-sync to the latest snapshot whenever the parent drafts change AND the editor isn't
  // dirty. If the user is mid-edit, we preserve their work.
  const dirty = draft !== snapshot
  useEffect(() => {
    if (!dirty) {
      setDraft(snapshot)
      setParseError(null)
      setSaveError(null)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [snapshot])

  async function save() {
    setSaving(true); setParseError(null); setSaveError(null)
    let parsed: SaveSystemSettings
    try {
      const raw: unknown = JSON.parse(draft)
      if (!raw || typeof raw !== 'object' || Array.isArray(raw)
          || !('variableProviders' in raw) || !('variables' in raw)
          || !Array.isArray((raw as Record<string, unknown>).variableProviders)
          || !Array.isArray((raw as Record<string, unknown>).variables)) {
        throw new Error('Expected an object with `variableProviders: []` and `variables: []`.')
      }
      const obj = raw as Record<string, unknown>
      const defaultRaw = obj.defaultVariableProvider
      parsed = {
        defaultVariableProvider: typeof defaultRaw === 'string' && defaultRaw.trim() !== '' ? defaultRaw : null,
        variableProviders: obj.variableProviders as SystemProvider[],
        variables: obj.variables as SystemVariable[],
      }
    } catch (e) {
      setParseError(e instanceof Error ? e.message : String(e))
      setSaving(false)
      return
    }
    try {
      await api.saveSystemSettings(parsed)
      notifications.show({ color: 'teal', title: 'Saved', message: 'system.json updated.' })
      onSaved()
    } catch (e) {
      const msg = e instanceof ApiError ? e.message : String(e)
      setSaveError(msg)
      notifications.show({ color: 'red', title: 'Save failed', message: msg })
    } finally {
      setSaving(false)
    }
  }
  saveRef.current = save

  // Re-runs after a hidden tab is shown again, because that re-creates the editor and takes
  // any command bound to the previous instance with it.
  const onReady = useCallback((editor: monaco.editor.IStandaloneCodeEditor) => {
    editorRef.current = editor
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => saveRef.current())
  }, [])

  return (
    <Stack gap="xs" h="100%">
      <Group justify="space-between" align="center">
        <Tooltip label={systemDir + '/system.json'} withArrow>
          <Code>system.json</Code>
        </Tooltip>
        <Group gap="xs">
          {dirty && (
            <Button
              variant="default" size="xs"
              onClick={() => { setDraft(snapshot); setParseError(null); setSaveError(null) }}
              disabled={saving}
            >
              Revert
            </Button>
          )}
          <Button
            size="xs"
            leftSection={<IconDeviceFloppy size={12} />}
            onClick={() => void save()}
            disabled={!dirty || saving}
            loading={saving}
          >
            Save source
          </Button>
        </Group>
      </Group>
      <Text size="xs" c="dimmed">
        Edits are validated server-side. Secret provider settings and secret variable
        values are masked as <Code fz="xs">"***"</Code> — leaving the mask in place keeps the stored
        value; replacing it writes a new one.
      </Text>

      {parseError && (
        <Alert color="red" variant="light" icon={<IconAlertCircle size={14} />} title="Invalid JSON">
          <Text size="sm">{parseError}</Text>
        </Alert>
      )}
      {saveError && (
        <Alert color="red" variant="light" icon={<IconAlertCircle size={14} />}>
          <Text size="sm">{saveError}</Text>
        </Alert>
      )}

      <Box
        style={{
          flex: 1,
          minHeight: 0,
          border: '1px solid var(--mantine-color-default-border)',
          borderRadius: 'var(--mantine-radius-sm)',
          overflow: 'hidden',
        }}
      >
        <MonacoEditor
          language="json"
          value={draft}
          onChange={setDraft}
          theme={monacoTheme}
          onReady={onReady}
        />
      </Box>
    </Stack>
  )
}

// ----------- helpers ------------------------------------------------------------------

let idCounter = 0
function nextId(): string { return `s-${++idCounter}-${Math.random().toString(36).slice(2, 6)}` }

function shortenHome(p: string): string {
  // Best-effort tilde — we don't know the user profile path in the browser, but the
  // common-case POSIX home (`/Users/<name>` or `/home/<name>`) is easy to spot.
  const m = p.match(/^(\/Users\/[^/]+|\/home\/[^/]+)(\/.*)?$/)
  return m ? '~' + (m[2] ?? '') : p
}

// ----------- AI assistant tab ---------------------------------------------------------

const AI_PROVIDERS: { value: AiProviderName; label: string; docs: string; install: string; placeholder: string }[] = [
  { value: 'copilot', label: 'GitHub Copilot CLI', docs: 'https://docs.github.com/copilot/github-copilot-cli', install: 'copilot', placeholder: '/opt/homebrew/bin/copilot' },
  { value: 'claude-code', label: 'Claude Code', docs: 'https://claude.com/claude-code', install: 'claude', placeholder: '~/.claude/local/claude' },
  { value: 'codex', label: 'OpenAI Codex CLI', docs: 'https://developers.openai.com/codex/cli', install: 'codex', placeholder: '~/.npm-global/bin/codex' },
]

/** One binary override per provider, kept side by side so switching providers doesn't lose
 *  the path typed for the other one — they are all persisted together. */
type CliPaths = Record<AiProviderName, string>

function pathsOf(c: AiConfig | null): CliPaths {
  return { copilot: c?.copilotCliPath ?? '', 'claude-code': c?.claudeCliPath ?? '', codex: c?.codexCliPath ?? '' }
}

/**
 * Self-contained AI config panel. Unlike the providers/variables tabs (which share the
 * page-level Save button), this manages its own load + save against `/api/ai/*` so the AI
 * settings persist independently of the variable-provider settings. Everything here lands in
 * the `ai` block of `system.json`; the footer says where that file is.
 */
function AiSettingsTab() {
  const [config, setConfig] = useState<AiConfig | null>(null)
  const [provider, setProvider] = useState<AiProviderName>('copilot')
  const [model, setModel] = useState<string | null>(null)
  const [paths, setPaths] = useState<CliPaths>(pathsOf(null))
  const [catalog, setCatalog] = useState<AiModels | null>(null)
  const [modelsLoading, setModelsLoading] = useState(false)
  const [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [detecting, setDetecting] = useState(false)
  const [testing, setTesting] = useState(false)
  const [testMsg, setTestMsg] = useState<{ ok: boolean; text: string } | null>(null)
  const [error, setError] = useState<string | null>(null)
  // Which provider the current catalog belongs to — null until the first fetch, so opening
  // the panel doesn't clear a saved model the way an actual provider switch does.
  const fetchedFor = useRef<AiProviderName | null>(null)

  const load = async () => {
    setLoading(true); setError(null)
    try {
      const c = await api.aiConfig()
      setConfig(c)
      setProvider(c.provider ?? 'copilot')
      setModel(c.model)
      setPaths(pathsOf(c))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : String(e))
    } finally { setLoading(false) }
  }
  useEffect(() => { void load() }, [])

  const meta = AI_PROVIDERS.find((p) => p.value === provider)!
  const pathValue = paths[provider]
  const setPathValue = (v: string) => setPaths((cur) => ({ ...cur, [provider]: v }))
  // The catalog follows the path field too — once Detect (or the user) fills in a binary the
  // list should appear without a save — but debounced, since every fetch may spawn the CLI.
  const [debouncedPath] = useDebouncedValue(pathValue.trim(), 400)

  // Each provider exposes its own catalog, so the list has to follow the *draft* provider —
  // not the persisted one — or flipping to Claude Code would keep listing Copilot's GPT models.
  useEffect(() => {
    if (loading) return
    const switched = fetchedFor.current !== null && fetchedFor.current !== provider
    fetchedFor.current = provider
    let cancelled = false
    setModelsLoading(true)
    void (async () => {
      try {
        const r = await api.aiModels({ provider, cliPath: debouncedPath || null })
        if (cancelled) return
        setCatalog(r)
        // Drop a pick the new provider can't serve (Copilot's "auto" has no Claude Code
        // equivalent), but keep ids both share, e.g. claude-sonnet-5.
        if (switched) setModel((m) => (m && r.models.some((x) => x.id === m) ? m : null))
      } catch {
        if (!cancelled) setCatalog(null)
      } finally {
        if (!cancelled) setModelsLoading(false)
      }
    })()
    return () => { cancelled = true }
  }, [provider, debouncedPath, loading])

  const draft = (): SaveAiConfig => ({
    provider,
    model: model?.trim() || null,
    copilotCliPath: paths.copilot.trim() || null,
    claudeCliPath: paths['claude-code'].trim() || null,
    codexCliPath: paths.codex.trim() || null,
  })

  const dirty = useMemo(() => {
    if (!config) return false
    return JSON.stringify(draft()) !== JSON.stringify({
      provider: config.provider ?? 'copilot',
      model: config.model,
      copilotCliPath: config.copilotCliPath,
      claudeCliPath: config.claudeCliPath,
      codexCliPath: config.codexCliPath,
    })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [config, provider, model, paths])

  async function detect() {
    setDetecting(true); setTestMsg(null); setError(null)
    try {
      const r = await api.detectAiCli(provider, pathValue.trim() || null)
      if (r.ok && r.path) {
        setPathValue(r.path)
        setTestMsg({ ok: true, text: `Found ${r.version ?? 'CLI'} at ${r.path}` })
      } else {
        setTestMsg({ ok: false, text: r.error ?? 'CLI not found.' })
      }
    } catch (e) {
      setTestMsg({ ok: false, text: e instanceof ApiError ? e.message : String(e) })
    } finally { setDetecting(false) }
  }

  async function test() {
    setTesting(true); setTestMsg(null); setError(null)
    try {
      const r = await api.testAiConfig(draft())
      if (r.ok) {
        const ver = r.diagnostics?.cliVersion ? ` — ${r.diagnostics.cliVersion}` : ''
        const source = r.diagnostics?.modelSource === 'live' ? 'reported by the CLI' : 'from the built-in list'
        setTestMsg({ ok: true, text: `Connected${ver}. ${r.modelCount} model(s) ${source}.` })
      } else {
        setTestMsg({ ok: false, text: r.error ?? 'Test failed.' })
      }
    } catch (e) {
      setTestMsg({ ok: false, text: e instanceof ApiError ? e.message : String(e) })
    } finally { setTesting(false) }
  }

  async function save() {
    setBusy(true); setError(null)
    try {
      const saved = await api.saveAiConfig(draft())
      setConfig(saved)
      notifications.show({ color: 'teal', title: 'Saved', message: 'AI settings updated.' })
    } catch (e) {
      const msg = e instanceof ApiError ? e.message : String(e)
      setError(msg)
      notifications.show({ color: 'red', title: 'Save failed', message: msg })
    } finally { setBusy(false) }
  }

  if (loading) {
    return (
      <Stack align="center" justify="center" gap="xs" py="xl">
        <Loader size="sm" />
        <Text size="sm" c="dimmed">Loading AI settings…</Text>
      </Stack>
    )
  }

  const models = catalog?.models ?? []
  const byId = new Map(models.map((m) => [m.id, m]))
  const modelData = models.map((m) => ({ value: m.id, label: m.name ?? m.id }))
  // A saved id the current list doesn't carry (typed under an older build, or the list is a
  // fallback) still has to render, or the field would look empty while the value is set.
  if (model && !byId.has(model)) modelData.unshift({ value: model, label: model })
  const cliDefault = models.find((m) => m.isDefault)

  const sourceLine = (() => {
    if (modelsLoading) return { warn: false, text: `Asking ${meta.label} for its models…` }
    if (!catalog) return { warn: true, text: 'Could not load the model list.' }
    if (catalog.source === 'live') return { warn: false, text: `${models.length} models reported by ${meta.label} on this machine.` }
    if (models.length === 0) return { warn: true, text: catalog.sourceDetail ?? 'No models available.' }
    return { warn: true, text: `Built-in list — ${meta.label} could not be asked${catalog.sourceDetail ? `: ${catalog.sourceDetail}` : '.'}` }
  })()

  return (
    <Stack gap="md" maw={640}>
      <Box>
        <Text fw={600} size="sm">Request assistant</Text>
        <Text c="dimmed" size="xs">
          Tap drives a local AI CLI you already have installed — GitHub Copilot CLI, Claude Code or
          OpenAI Codex — under its existing sign-in, so no API key is stored here. Pick a provider,
          point Tap at the binary if it isn't auto-detected, then test the connection.
        </Text>
      </Box>

      {error && <Alert color="red" icon={<IconAlertCircle size={14} />}>{error}</Alert>}

      <Select
        label="Provider"
        data={AI_PROVIDERS.map((p) => ({ value: p.value, label: p.label }))}
        value={provider}
        onChange={(v) => { if (v) { setProvider(v as AiProviderName); setTestMsg(null) } }}
        allowDeselect={false}
      />

      <TextInput
        label={`${meta.label} path`}
        description={`Leave blank to auto-detect the "${meta.install}" binary on PATH and common install locations.`}
        placeholder={meta.placeholder}
        value={pathValue}
        onChange={(e) => setPathValue(e.currentTarget.value)}
        styles={{ input: { fontFamily: 'var(--mono)' } }}
        rightSectionWidth={96}
        rightSection={
          <Button size="compact-xs" variant="light" leftSection={<IconSearch size={12} />} onClick={() => void detect()} loading={detecting}>
            Detect
          </Button>
        }
      />

      <Box>
        <Select
          label="Default model"
          description="Used when a request doesn't pick a specific model. Leave empty to let the CLI choose."
          placeholder={cliDefault ? `Provider default (${cliDefault.name ?? cliDefault.id})` : 'Provider default'}
          data={modelData}
          value={model}
          onChange={setModel}
          searchable
          clearable
          nothingFoundMessage={modelsLoading ? 'Loading…' : 'No matching model'}
          renderOption={({ option, checked }) => {
            const m = byId.get(option.value)
            return (
              <Group gap="xs" wrap="nowrap" style={{ flex: 1, minWidth: 0 }}>
                <Box style={{ flex: 1, minWidth: 0 }}>
                  <Group gap={6} wrap="nowrap">
                    <Text size="sm">{option.label}</Text>
                    {m && m.name && m.name !== m.id && (
                      <Text size="xs" c="dimmed" style={{ fontFamily: 'var(--mono)' }}>{m.id}</Text>
                    )}
                    {m?.isDefault && <Badge size="xs" variant="light" color="gray">default</Badge>}
                  </Group>
                  {m?.description && <Text size="xs" c="dimmed" lineClamp={1}>{m.description}</Text>}
                </Box>
                {checked && <IconCheck size={14} />}
              </Group>
            )
          }}
        />
        <Group gap={6} mt={6} wrap="nowrap" align="flex-start">
          {modelsLoading
            ? <Loader size={12} mt={2} />
            : sourceLine.warn
              ? <IconAlertTriangle size={12} style={{ flexShrink: 0, marginTop: 2, color: 'var(--mantine-color-yellow-7)' }} />
              : <IconCheck size={12} style={{ flexShrink: 0, marginTop: 2, color: 'var(--mantine-color-teal-6)' }} />}
          <Text size="xs" c="dimmed">{sourceLine.text}</Text>
        </Group>
      </Box>

      {testMsg && (
        <Alert
          color={testMsg.ok ? 'teal' : 'red'}
          icon={testMsg.ok ? <IconCheck size={14} /> : <IconAlertCircle size={14} />}
          variant="light"
        >
          {testMsg.text}
        </Alert>
      )}

      <Divider />

      <Group justify="space-between">
        <Anchor href={meta.docs} target="_blank" size="xs" c="dimmed">
          {meta.label} setup docs ↗
        </Anchor>
        <Group gap="xs">
          <Button variant="default" leftSection={<IconSparkles size={14} />} onClick={() => void test()} loading={testing} disabled={busy}>
            Test connection
          </Button>
          <Button leftSection={<IconDeviceFloppy size={14} />} onClick={() => void save()} loading={busy} disabled={!dirty}>
            Save
          </Button>
        </Group>
      </Group>

      <Group gap="md" justify="space-between" align="flex-start" wrap="nowrap">
        <Text size="xs" c="dimmed" style={{ flex: 1, minWidth: 0 }}>
          Stored as the <Code fz="xs">ai</Code> block of{' '}
          <Code fz="xs">{config ? shortenHome(config.path) : 'system.json'}</Code>
          {config?.persisted ? '' : ' once saved'} — provider, default model and CLI paths only.
        </Text>
        {config?.persisted && (
          <Group gap="xs" wrap="nowrap" style={{ flexShrink: 0 }}>
            <Badge variant="light" color="gray" size="sm">Saved</Badge>
            <Anchor
              component="button"
              type="button"
              size="xs"
              c="red"
              onClick={async () => {
                try { await api.clearAiConfig(); await load(); notifications.show({ color: 'gray', message: 'AI settings cleared.' }) }
                catch (e) { setError(e instanceof ApiError ? e.message : String(e)) }
              }}
            >
              Reset to defaults
            </Anchor>
          </Group>
        )}
      </Group>
    </Stack>
  )
}
