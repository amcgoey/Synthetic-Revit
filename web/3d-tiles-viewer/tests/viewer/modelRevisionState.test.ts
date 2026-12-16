import { describe, expect, it } from 'vitest';
import { ModelRevisionState } from '../../src/viewer/modelRevisionState';

describe('ModelRevisionState', () => {
  it('accepts strictly increasing revisions and rejects stale or duplicate revisions', () => {
    const state = new ModelRevisionState();

    expect(state.acceptRevision(1)).toBe(true);
    expect(state.activeRevision).toBe(1);

    expect(state.acceptRevision(1)).toBe(false);
    expect(state.acceptRevision(0)).toBe(false);
    expect(state.activeRevision).toBe(1);

    expect(state.acceptRevision(3)).toBe(true);
    expect(state.acceptRevision(2)).toBe(false);
    expect(state.activeRevision).toBe(3);
  });

  it('preserves model visibility when tilesStatus transitions to error', () => {
    const state = new ModelRevisionState();
    state.markModelLoaded(1);
    state.setTilesStatus('error', 'HTTP 403');

    expect(state.hasModel).toBe(true);
    expect(state.isModelVisible).toBe(true);
    expect(state.tilesStatus).toBe('error');
    expect(state.tilesErrorMessage).toBe('HTTP 403');
  });
});
