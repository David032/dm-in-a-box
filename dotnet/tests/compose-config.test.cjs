const { spawnSync } = require('node:child_process');
const { test } = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');

const root = path.resolve(__dirname, '../..');

function config(file, extraEnv = {}) {
  const env = {
    ...process.env,
    APP_USERNAME: 'player',
    APP_PASSWORD: 'test-password-long',
    DATABASE_PASSWORD: 'test-database-password',
    DOTNET_DATABASE_CONFIRMATION: '',
    CAMPAIGN_WORKER_ENABLED: '',
    ...extraEnv,
  };
  delete env.COMPOSE_PROJECT_NAME;
  return spawnSync('docker', [
    'compose', '--env-file', '.env.example', '-f', file, 'config', '--format', 'json',
  ], { cwd: root, env, encoding: 'utf8' });
}

test('default Compose refuses to start without explicit database preparation', () => {
  const result = config('docker-compose.yml');
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /DOTNET_DATABASE_CONFIRMATION/);
});

test('default Compose isolates the .NET database and disables its worker', () => {
  const result = config('docker-compose.yml', {
    DOTNET_DATABASE_CONFIRMATION: 'prepared',
    DATABASE_URL: 'jdbc:postgresql://unexpected-host/production',
    CAMPAIGN_WORKER_ENABLED: 'true',
  });
  assert.equal(result.status, 0, result.stderr);
  const compose = JSON.parse(result.stdout);
  assert.equal(compose.name, 'dm-in-a-box-net-default');
  assert.equal(compose.volumes.campaign_data.external, true);
  assert.equal(compose.volumes.campaign_data.name, 'dm-in-a-box-net-default-campaign');
  assert.equal(compose.services.app.build.dockerfile, 'dotnet/Dockerfile');
  assert.equal(compose.services.app.environment.DATABASE_URL, 'jdbc:postgresql://db:5432/campaign');
  assert.equal(compose.services.app.environment.CAMPAIGN_WORKER_ENABLED, 'false');
  assert.equal(compose.services.app.ports[0].host_ip, '127.0.0.1');
  assert.equal(compose.services.app.depends_on['ollama-pull'].condition, 'service_completed_successfully');
});

test('the Java backup retains its separate project-scoped database', () => {
  const result = config('docker-compose.java.yml');
  assert.equal(result.status, 0, result.stderr);
  const compose = JSON.parse(result.stdout);
  assert.equal(compose.services.app.build.dockerfile, 'Dockerfile');
  assert.notEqual(compose.volumes.campaign_data.external, true);
  assert.notEqual(compose.volumes.campaign_data.name, 'dm-in-a-box-net-default-campaign');
});
