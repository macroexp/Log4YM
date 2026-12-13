import { describe, it, expect } from 'vitest';
import { isAiConfigured, type AiSettings } from '../../store/settingsStore';

const base: AiSettings = {
  provider: 'anthropic',
  apiKey: '',
  baseUrl: '',
  model: 'claude-sonnet-4-5-20250929',
  autoGenerateTalkPoints: true,
  includeQrzProfile: true,
  includeQsoHistory: true,
  includeSpotComments: false,
};

describe('isAiConfigured', () => {
  it('needs an API key for Anthropic and OpenAI', () => {
    expect(isAiConfigured(base)).toBe(false);
    expect(isAiConfigured({ ...base, apiKey: '   ' })).toBe(false);
    expect(isAiConfigured({ ...base, apiKey: 'sk-ant-x' })).toBe(true);
    expect(isAiConfigured({ ...base, provider: 'openai', apiKey: 'sk-x' })).toBe(true);
  });

  it('needs an endpoint and a model, but no key, for OpenAI-compatible', () => {
    const local: AiSettings = { ...base, provider: 'openai-compatible', model: '' };
    expect(isAiConfigured(local)).toBe(false);
    expect(isAiConfigured({ ...local, baseUrl: 'http://localhost:11434/v1' })).toBe(false);
    expect(isAiConfigured({ ...local, baseUrl: 'http://localhost:11434/v1', model: 'llama3.2' })).toBe(true);
    expect(isAiConfigured({ ...local, baseUrl: '  ', model: 'llama3.2' })).toBe(false);
  });

  it('tolerates settings saved before baseUrl existed', () => {
    const legacy = { ...base, provider: 'openai-compatible', model: 'llama3.2' } as Partial<AiSettings>;
    delete legacy.baseUrl;
    expect(isAiConfigured(legacy as AiSettings)).toBe(false);
  });
});
