import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { apiRequest, errorMessage } from '../../api/client';
import type { PlatformSettings } from '../../api/types';
import { ErrorState, Loading } from '../../components/Feedback';
import { useToast } from '../../context/ToastContext';

function isValidCommissionInput(value: number): boolean {
  if (!Number.isFinite(value) || value < 10 || value > 50) {
    return false;
  }
  return Math.abs(Math.round(value * 100) - value * 100) < 1e-8;
}

export function AdminSettingsPage() {
  const toast = useToast();
  const [settings, setSettings] = useState<PlatformSettings | null>(null);
  const [commissionInput, setCommissionInput] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const result = await apiRequest<PlatformSettings>('/admin/settings');
      setSettings(result);
      setCommissionInput(String(result.commissionPercent));
    } catch (caught) {
      setError(errorMessage(caught, 'Could not load platform settings.'));
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  const save = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const trimmed = commissionInput.trim();
    const value = Number(trimmed);
    if (!trimmed || !isValidCommissionInput(value)) {
      toast.error(
        'Commission must be between 10% and 50% with at most two decimal places.',
      );
      return;
    }

    setSaving(true);
    try {
      const updated = await apiRequest<PlatformSettings>(
        '/admin/settings/commission',
        {
          method: 'PUT',
          body: { commissionPercent: value },
        },
      );
      setSettings(updated);
      setCommissionInput(String(updated.commissionPercent));
      toast.success(`Commission rate updated to ${updated.commissionPercent}%.`);
    } catch (caught) {
      toast.error(errorMessage(caught, 'Could not update the commission rate.'));
    } finally {
      setSaving(false);
    }
  };

  if (loading) {
    return <Loading label="Loading platform settings" />;
  }

  if (error || !settings) {
    return (
      <div className="wrap sec">
        <ErrorState
          message={error ?? 'Could not load platform settings.'}
          onRetry={() => void load()}
        />
      </div>
    );
  }

  return (
    <div className="wrap sec">
      <div className="page-head">
        <div>
          <span className="mono muted" style={{ fontSize: '.7rem' }}>
            Admin desk
          </span>
          <h1 className="h2">Platform settings</h1>
          <p className="muted" style={{ marginTop: 8 }}>
            Commission is deducted automatically from each paid ticket. The
            organizer receives the remainder.
          </p>
        </div>
        <span className="status s-draft">{settings.commissionPercent}% rate</span>
      </div>

      <div className="panel">
        {settings.isMainAdmin ? (
          <form noValidate onSubmit={(event) => void save(event)}>
            <div className="field" style={{ maxWidth: 320 }}>
              <label htmlFor="commission-percent">
                Commission percentage (10–50%)
              </label>
              <input
                id="commission-percent"
                type="number"
                min={10}
                max={50}
                step={0.01}
                value={commissionInput}
                disabled={saving}
                onChange={(inputEvent) =>
                  setCommissionInput(inputEvent.target.value)
                }
              />
              <span className="hint">
                Only the main admin can change this rate. New rates apply to
                future ticket payments only; refunds and completed sales are not
                recalculated.
              </span>
            </div>
            <div className="form-actions" style={{ marginTop: 18 }}>
              <button
                type="submit"
                className="btn btn-lime"
                disabled={saving}
              >
                {saving ? 'Saving…' : 'Save commission rate'}
              </button>
            </div>
          </form>
        ) : (
          <div>
            <div className="balance">{settings.commissionPercent}%</div>
            <p className="muted" style={{ marginTop: 12 }}>
              Only the main admin can change the platform commission. You are
              signed in as an admin moderator, so this setting is read-only for
              you.
            </p>
          </div>
        )}
      </div>
    </div>
  );
}
