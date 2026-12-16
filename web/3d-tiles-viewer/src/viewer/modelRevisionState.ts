import type { TilesStatusValue } from '../contracts/ipc';

export class ModelRevisionState {
  private _activeRevision = 0;
  private _hasModel = false;
  private _tilesStatus: TilesStatusValue = 'loading';
  private _tilesErrorMessage: string | undefined;

  public get activeRevision(): number {
    return this._activeRevision;
  }

  public get hasModel(): boolean {
    return this._hasModel;
  }

  public get isModelVisible(): boolean {
    // Model visibility is always preserved even when 3D Tiles fail to load.
    return this._hasModel;
  }

  public get tilesStatus(): TilesStatusValue {
    return this._tilesStatus;
  }

  public get tilesErrorMessage(): string | undefined {
    return this._tilesErrorMessage;
  }

  public acceptRevision(revision: number): boolean {
    if (!Number.isInteger(revision) || revision <= this._activeRevision) {
      return false;
    }
    this._activeRevision = revision;
    return true;
  }

  public markModelLoaded(revision: number): void {
    this._activeRevision = Math.max(this._activeRevision, revision);
    this._hasModel = true;
  }

  public setTilesStatus(status: TilesStatusValue, message?: string): void {
    this._tilesStatus = status;
    this._tilesErrorMessage = status === 'error' ? message : undefined;
  }
}
