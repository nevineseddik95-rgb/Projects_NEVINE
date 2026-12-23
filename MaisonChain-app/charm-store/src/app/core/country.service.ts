import { Injectable, computed, inject, signal } from '@angular/core';
import { ApiService } from './api.service';
import { LanguageService } from './language.service';

export interface Country {
  id: string;
  name: string;
  currency: string;
  symbol: string;
  kmfPerUnit: number;
  decimals: number;
  dialCode: string | null;
  enabled: boolean;
  isDefault: boolean;
}

const STORAGE_KEY = 'charm_country';
const BASE_CURRENCY = 'KMF';

/**
 * Prices are stored in Comorian francs only. A country carries the owner's manual rate,
 * so switching countries changes what the shopper sees, never what the shop is owed.
 */
@Injectable({ providedIn: 'root' })
export class CountryService {
  private api = inject(ApiService);
  private language = inject(LanguageService);
  private loading = false;

  readonly countries = signal<Country[]>([]);
  readonly selectedId = signal<string | null>(readStored());

  readonly visible = computed(() => this.countries().filter(country => country.enabled));
  readonly current = computed<Country | null>(() => {
    const visible = this.visible();
    return visible.find(country => country.id === this.selectedId())
      ?? visible.find(country => country.isDefault)
      ?? visible[0]
      ?? null;
  });
  readonly showSwitcher = computed(() => this.visible().length > 1);
  readonly isBase = computed(() => {
    const country = this.current();
    return country === null || country.currency.toUpperCase() === BASE_CURRENCY;
  });

  constructor() {
    this.load();
  }

  load(): void {
    if (this.loading) return;
    this.loading = true;
    this.api.list<Country>('countries').subscribe({
      next: rows => this.countries.set((rows ?? []).map(row => this.normalize(row))),
      error: () => (this.loading = false)
    });
  }

  /** Reload keeps the shopper's pick when the country still exists, otherwise falls back to the default. */
  refresh(): void {
    this.loading = false;
    this.load();
  }

  select(id: string | null): void {
    this.selectedId.set(id);
    try {
      if (id) localStorage.setItem(STORAGE_KEY, id);
      else localStorage.removeItem(STORAGE_KEY);
    } catch {
      /* storage unavailable */
    }
  }

  /** KMF -> the shopper's currency. */
  toCurrency(kmf: number): number {
    const country = this.current();
    if (!country || country.kmfPerUnit <= 0) return kmf;
    return this.round(kmf / country.kmfPerUnit, country.decimals);
  }

  /** The shopper's currency -> KMF, the amount the shop actually books. */
  toKmf(local: number): number {
    const country = this.current();
    if (!country || country.kmfPerUnit <= 0) return Math.round(local);
    return Math.round(local * country.kmfPerUnit);
  }

  format(value: number | string | null | undefined): string {
    if (value === null || value === undefined || value === '') return '';
    const amount = Number(value);
    if (isNaN(amount)) return '';
    const country = this.current();
    if (!country) return this.number(amount, 0) + ' ' + BASE_CURRENCY;
    return this.number(this.toCurrency(amount), country.decimals) + ' ' + country.symbol;
  }

  get decimals(): number { return this.current()?.decimals ?? 0; }
  get step(): number { return this.decimals === 2 ? 0.01 : this.decimals === 1 ? 0.1 : 1; }
  get currencyLabel(): string { return this.current()?.symbol ?? BASE_CURRENCY; }
  get dialCode(): string { return this.current()?.dialCode ?? ''; }

  private round(value: number, decimals: number): number {
    const factor = 10 ** decimals;
    return Math.round((value + Number.EPSILON) * factor) / factor;
  }

  private number(value: number, decimals: number): string {
    return new Intl.NumberFormat(this.language.locale(), {
      minimumFractionDigits: decimals,
      maximumFractionDigits: decimals
    }).format(value).replace(/[\u202f\u00a0]/g, ' ');
  }

  private normalize(row: any): Country {
    return {
      id: String(row.Id ?? row.id),
      name: row.Name ?? row.name ?? '',
      currency: row.Currency ?? row.currency ?? BASE_CURRENCY,
      symbol: row.Symbol ?? row.symbol ?? BASE_CURRENCY,
      kmfPerUnit: Number(row.KmfPerUnit ?? row.kmfPerUnit ?? 1) || 1,
      decimals: Math.min(2, Math.max(0, Number(row.Decimals ?? row.decimals ?? 0))),
      dialCode: row.DialCode ?? row.dialCode ?? null,
      enabled: row.Enabled ?? row.enabled ?? true,
      isDefault: row.IsDefault ?? row.isDefault ?? false
    };
  }
}

function readStored(): string | null {
  try { return localStorage.getItem(STORAGE_KEY); } catch { return null; }
}
