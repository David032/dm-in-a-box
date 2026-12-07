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
    OLLAMA_MODEL: 'gemma4:e2b',
    OLLAMA_BASE_URL: 'http://ollama:11434',
    CAMPAIGN_WORKER_ENABLED: '',
    ...extraEnv,
  };
  delete env.COMPOSE_PROJECT_NAME;
  return spawnSync('docker', [
    'compose', '--env-file', '.env.example', '-f', file, 'config', '--format', 'json',
  ], { cwd: root, env, encoding: 'utf8' });
}

test('default Compose configures the .NET app, internal database and bundled model', () => {
  const result = config('docker-compose.yml');
  assert.equal(result.status, 0, result.stderr);
  const compose = JSON.parse(result.stdout);
  assert.notEqual(compose.volumes.campaign_data.external, true);
  assert.equal(compose.services.app.build.dockerfile, 'dotnet/Dockerfile');
  assert.equal(compose.services.app.environment.DATABASE_URL, 'jdbc:postgresql://db:5432/campaign');
  assert.equal(compose.services.app.environment.CAMPAIGN_WORKER_ENABLED, 'true');
  assert.equal(compose.services.app.ports[0].host_ip, '127.0.0.1');
  assert.equal(compose.services.app.depends_on.db.condition, 'service_healthy');
  assert.equal(compose.services.app.depends_on['ollama-pull'].condition, 'service_completed_successfully');
  assert.equal(compose.services['ollama-pull'].environment.OLLAMA_HOST, 'http://ollama:11434');
  assert.deepEqual(compose.services['ollama-pull'].command, ['pull', 'gemma4:e2b']);
});

test('default Compose permits disabling the worker without changing its internal database', () => {
  const result = config('docker-compose.yml', {
    DATABASE_URL: 'jdbc:postgresql://unexpected-host/production',
    CAMPAIGN_WORKER_ENABLED: 'false',
  });
  assert.equal(result.status, 0, result.stderr);
  const compose = JSON.parse(result.stdout);
  assert.equal(compose.services.app.environment.DATABASE_URL, 'jdbc:postgresql://db:5432/campaign');
  assert.equal(compose.services.app.environment.CAMPAIGN_WORKER_ENABLED, 'false');
});

test('the Java backup retains the original project-scoped database', () => {
  const result = config('docker-compose.java.yml');
  assert.equal(result.status, 0, result.stderr);
  const compose = JSON.parse(result.stdout);
  const dotnet = JSON.parse(config('docker-compose.yml').stdout);
  assert.equal(compose.services.app.build.dockerfile, 'Dockerfile');
  assert.notEqual(compose.volumes.campaign_data.external, true);
  assert.equal(compose.volumes.campaign_data.name, dotnet.volumes.campaign_data.name);
});
