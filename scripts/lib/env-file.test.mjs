import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { ensureEnvFile, buildApiEnv, buildWorkerEnv } from './env-file.mjs';
test('dev secrets are generated once and host allowlist supports Docker SSR', () => {
  const directory = mkdtempSync(join(tmpdir(), 'bep-env-'));
  try {
    const example = join(directory, 'example');
    const actual = join(directory, 'actual');
    writeFileSync(example, 'POSTGRES_PASSWORD=\nREDIS_PASSWORD=\nRABBITMQ_DEFAULT_PASS=\n');
    const first = ensureEnvFile(example, actual);
    const second = ensureEnvFile(example, actual);
    assert.deepEqual(first, second);
    for (const key of ['POSTGRES_PASSWORD', 'REDIS_PASSWORD', 'RABBITMQ_DEFAULT_PASS']) assert.match(first[key], /^[A-Za-z0-9_-]{32}$/);
    const env = buildApiEnv({ ...first, POSTGRES_PORT: '5432', POSTGRES_DB: 'sample', POSTGRES_USER: 'sample', REDIS_PORT: '6379', RABBITMQ_PORT: '5672', RABBITMQ_DEFAULT_USER: 'sample' });
    assert.equal(env.ASPNETCORE_ENVIRONMENT, 'Development');
    assert.ok(env.AllowedHosts.includes('localhost'));
    assert.equal(env.SePay__Mode, 'Fake');
    assert.equal(env.Telegram__Mode, 'Fake');
  } finally { rmSync(directory, { recursive: true, force: true }); }
});

test('JWT signing key is generated once with 48 bytes and auth settings reach API', () => {
  const directory = mkdtempSync(join(tmpdir(), 'bep-jwt-env-'));
  try {
    const example = join(directory, 'example');
    const actual = join(directory, 'actual');
    writeFileSync(example, 'Jwt__SigningKey=\nAuth__RefreshCookie__Secure=false\n');
    const first = ensureEnvFile(example, actual);
    const second = ensureEnvFile(example, actual);
    assert.equal(first.Jwt__SigningKey, second.Jwt__SigningKey);
    assert.ok(Buffer.from(first.Jwt__SigningKey, 'base64').length >= 48);
    const api = buildApiEnv(first);
    assert.equal(api.Jwt__SigningKey, first.Jwt__SigningKey);
    assert.equal(api.Auth__RefreshCookie__Secure, 'false');
  } finally { rmSync(directory, { recursive: true, force: true }); }
});

test('SePay webhook key is generated once and reaches API and Worker env', () => {
  const directory = mkdtempSync(join(tmpdir(), 'bep-sepay-env-'));
  try {
    const example = join(directory, 'example');
    const actual = join(directory, 'actual');
    writeFileSync(example, 'SePay__WebhookKey=\n');
    const first = ensureEnvFile(example, actual);
    const second = ensureEnvFile(example, actual);
    assert.ok(first.SePay__WebhookKey.length >= 32);
    assert.equal(first.SePay__WebhookKey, second.SePay__WebhookKey);
    assert.equal(buildApiEnv(first).SePay__WebhookKey, first.SePay__WebhookKey);
  } finally { rmSync(directory, { recursive: true, force: true }); }
});

test('seed account configuration reaches the CLI without generated passwords', () => {
  const input = { SEED_OWNER_USERNAME: 'owner', SEED_OWNER_NAME: 'Owner', SEED_OWNER_PASSWORD: 'test-seed-only-password', SEED_MANAGER_PASSWORD: 'test-manager-only-password' };
  const actual = buildApiEnv(input);
  for (const [key, value] of Object.entries(input)) assert.equal(actual[key], value);
});

test('Telegram webhook secret reaches API and Worker, bot token only Worker', () => {
  const input = { Telegram__WebhookSecret: 'webhook-secret-for-test-only-123456', Telegram__BotUsername: 'bep_bot', Telegram__WebhookUrl: 'https://example.test/api/v1/webhooks/telegram', Telegram__BotToken: '123456:fake' };
  const api = buildApiEnv(input);
  const worker = buildWorkerEnv(input);
  assert.equal(api.Telegram__WebhookSecret, input.Telegram__WebhookSecret);
  assert.equal(api.Telegram__BotUsername, 'bep_bot');
  assert.equal(api.Telegram__BotToken, undefined);
  assert.equal(api.Telegram__WebhookUrl, undefined);
  assert.equal(worker.Telegram__WebhookSecret, input.Telegram__WebhookSecret);
  assert.equal(worker.Telegram__WebhookUrl, input.Telegram__WebhookUrl);
});

test('Telegram bot token reaches Worker env only, not API env', () => {
  const input = { Telegram__Mode: 'Live', Telegram__BotToken: '123456:fake-token-for-test' };
  const api = buildApiEnv(input);
  const worker = buildWorkerEnv(input);
  assert.equal(api.Telegram__Mode, 'Live');
  assert.equal(api.Telegram__BotToken, undefined);
  assert.equal(worker.Telegram__Mode, 'Live');
  assert.equal(worker.Telegram__BotToken, '123456:fake-token-for-test');
});

test('Media S3 settings reach API env', () => {
  const input = {
    Media__S3__ServiceUrl: 'http://localhost:9000',
    Media__S3__PublicBaseUrl: 'http://localhost:9000',
    Media__S3__AccessKey: 'bepthaymao',
    Media__S3__SecretKey: 'test-secret-only',
  };
  const api = buildApiEnv(input);
  for (const [key, value] of Object.entries(input)) assert.equal(api[key], value);
});
