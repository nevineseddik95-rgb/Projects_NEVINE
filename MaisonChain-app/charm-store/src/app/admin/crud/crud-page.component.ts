import { Component, DestroyRef, HostListener, OnInit, inject } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { debounceTime, finalize, timer } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { ImageFallbackDirective } from '../../core/image-fallback.directive';
import { KmfPipe } from '../../core/kmf.pipe';
import { LanguageService } from '../../core/language.service';
import { RealtimeService } from '../../core/realtime.service';
import { TranslatePipe } from '../../core/translate.pipe';
import { CrudConfig, Field, Option, RowAction } from '../../core/models';
import { whatsapp } from '../../core/sms';
import { TranslationParams } from '../../core/translations';

@Component({
  selector: 'app-crud-page',
  standalone: true,
  imports: [FormsModule, DatePipe, KmfPipe, ImageFallbackDirective, TranslatePipe],
  templateUrl: './crud-page.component.html'
})
export class CrudPageComponent implements OnInit {
  private api = inject(ApiService);
  private route = inject(ActivatedRoute);
  private destroyRef = inject(DestroyRef);
  private realtime = inject(RealtimeService);
  private auth = inject(AuthService);
  language = inject(LanguageService);

  cfg: CrudConfig = this.route.snapshot.data['config'];
  canEdit = this.auth.isOwner();
  canCreate = this.cfg.canCreate ?? this.canEdit;
  viewOnly = false;
  readonly whatsapp = whatsapp;

  rows: any[] = [];
  newOrderIds = new Set<string>();
  lookups: Record<string, any[]> = {};
  search = '';
  editing: any = null;
  isNew = false;
  saving = false;
  uploading = false;
  actionBusy = '';
  error = '';
  filtersOpen = false;
  creatingCustomer = false;
  savingCustomer = false;
  customerError = '';
  customerDraft = { fullName: '', email: '', phone: '', address: '' };
  draftModels: any[] = [];
  private customerReturnFocus: HTMLElement | null = null;

  viewMode: 'table' | 'cards' = 'table';
  density: 'comfortable' | 'compact' = 'comfortable';
  visibleKeys: string[] = [];

  sel: Record<string, any> = {};
  from: Record<string, string> = {};
  to: Record<string, string> = {};
  min: Record<string, number | null> = {};
  max: Record<string, number | null> = {};
  checks: Record<number, boolean> = {};
  sortKey = '';
  sortDir: 'asc' | 'desc' = 'asc';
  private previousBodyOverflow = '';
  private knownIds = new Set<string>();
  private loadedOnce = false;
  private loadSequence = 0;
  private highlightTimer?: ReturnType<typeof setTimeout>;

  get locale(): string { return this.language.locale(); }
  get singular(): string { return this.t(this.cfg.singular); }
  get title(): string { return this.t(this.cfg.title); }
  get editLabel(): string { return this.t(this.cfg.editLabel || 'common.edit'); }

  t(key: string, params: TranslationParams = {}): string { return this.language.t(key, params); }

  ngOnInit(): void {
    this.destroyRef.onDestroy(() => {
      if (this.highlightTimer) clearTimeout(this.highlightTimer);
    });
    this.load();
    this.clearFilters();
    this.loadLookups();
    this.loadViewPreferences();
    if (this.cfg.endpoint === 'commands') {
      this.sortKey = 'createdAt';
      this.sortDir = 'desc';
    }

    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(p => {
      const q = p.get('q');
      if (q !== null) this.search = q;
    });

    this.realtime.changes$.pipe(debounceTime(250), takeUntilDestroyed(this.destroyRef)).subscribe(res => {
      const all = res.includes('*');
      if (all || res.includes(this.cfg.endpoint)) this.load();
      if (all || this.cfg.fields.some(f => f.lookup && res.includes(f.lookup))) this.loadLookups();
    });

    if (this.cfg.endpoint === 'commands') {
      timer(10000, 10000).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
    }
  }

  load(): void {
    const sequence = ++this.loadSequence;
    this.api.list(this.cfg.endpoint).subscribe({
      next: rows => {
        if (sequence !== this.loadSequence) return;
        const incoming = new Set(rows.map(row => String(row.id)));
        if (this.cfg.endpoint === 'commands' && this.loadedOnce) {
          const fresh = rows.filter(row => !this.knownIds.has(String(row.id)));
          if (fresh.length) this.highlightNewOrders(fresh);
        }
        this.rows = rows;
        this.knownIds = incoming;
        this.loadedOnce = true;
        this.error = '';
      },
      error: () => {
        if (sequence === this.loadSequence) this.error = this.t('common.loadFailed');
      }
    });
  }

  private highlightNewOrders(rows: any[]): void {
    for (const row of rows) this.newOrderIds.add(String(row.id));
    if (this.highlightTimer) clearTimeout(this.highlightTimer);
    this.highlightTimer = setTimeout(() => this.newOrderIds.clear(), 6000);
  }

  isNewOrder(row: any): boolean {
    return this.newOrderIds.has(String(row.id));
  }

  private loadLookups(): void {
    const names = new Set(this.cfg.fields.filter(f => f.lookup).map(f => f.lookup!));
    // The product form files models inside it, so it needs the choices a model is built from.
    if (this.cfg.endpoint === 'product-groups') { names.add('colors'); names.add('sizes'); }
    for (const name of names) {
      this.api.list(name).subscribe({
        next: d => (this.lookups[name] = d),
        error: () => (this.error = this.t('common.lookupFailed', { name }))
      });
    }
  }

  get listFields(): Field[] { return this.cfg.fields.filter(f => !f.hideInList); }
  get visibleListFields(): Field[] {
    return this.listFields.filter(f => this.isColumnVisible(f.key));
  }
  isColumnVisible(key: string): boolean {
    return (this.cfg.endpoint === 'commands' && key === 'customizeName') || this.visibleKeys.includes(key);
  }
  get formFields(): Field[] {
    return this.cfg.fields.filter(f => !f.readonly
      && (!f.ownerOnly || this.canEdit)
      && this.isFormFieldVisible(f));
  }
  get visibleFormFields(): Field[] { return this.formFields.filter(f => !this.isProductDetail(f.key)); }
  get productDetailFields(): Field[] {
    return this.cfg.endpoint === 'commands'
      ? this.cfg.fields.filter(f => ['genreId', 'colorId', 'sizeId'].includes(f.key))
      : [];
  }
  private isFormFieldVisible(field: Field): boolean {
    if (typeof field.showInForm === 'function') return field.showInForm(this.editing ?? {}, this.isNew);
    return field.showInForm ?? field.showInDetail !== false;
  }
  get readonlyFields(): Field[] { return this.cfg.fields.filter(f => f.readonly && f.showInDetail !== false); }
  get detailFields(): Field[] { return this.cfg.fields.filter(f => f.showInDetail !== false); }
  get filterFields(): Field[] {
    return this.cfg.fields.filter(f => ['select', 'date', 'datetime', 'number', 'money'].includes(f.type));
  }

  get hasFilters(): boolean {
    return !!this.search.trim() ||
      Object.values(this.sel).some(v => v !== null && v !== undefined) ||
      Object.values(this.from).some(v => !!v) || Object.values(this.to).some(v => !!v) ||
      Object.values(this.min).some(v => v !== null && v !== undefined) ||
      Object.values(this.max).some(v => v !== null && v !== undefined) ||
      Object.values(this.checks).some(v => !!v);
  }

  clearFilters(): void {
    this.search = '';
    this.sel = {}; this.from = {}; this.to = {}; this.min = {}; this.max = {}; this.checks = {};
    for (const f of this.filterFields) {
      if (f.type === 'select') this.sel[f.key] = null;
      if (f.type === 'number' || f.type === 'money') { this.min[f.key] = null; this.max[f.key] = null; }
    }
  }

  sortBy(f: Field): void {
    if (this.sortKey === f.key) this.sortDir = this.sortDir === 'asc' ? 'desc' : 'asc';
    else { this.sortKey = f.key; this.sortDir = 'asc'; }
  }

  private sortVal(row: any, f: Field): number | string {
    const v = row[f.key];
    if (f.type === 'number' || f.type === 'money') return Number(v) || 0;
    if (f.type === 'select') return this.label(row, f).toLowerCase();
    return String(v ?? '').toLowerCase();
  }

  get filtered(): any[] {
    const q = this.search.trim().toLowerCase();
    let out = this.rows.filter(r => {
      const searchable = [JSON.stringify(r), ...this.cfg.fields.map(f => this.label(r, f))].join(' ').toLowerCase();
      if (q && !searchable.includes(q)) return false;
      for (const f of this.filterFields) {
        const v = r[f.key];
        if (f.type === 'select') {
          const s = this.sel[f.key];
          if (s !== null && s !== undefined && v !== s) return false;
        } else if (f.type === 'date' || f.type === 'datetime') {
          const d = v ? String(v).slice(0, 10) : '';
          const a = this.from[f.key], b = this.to[f.key];
          if ((a || b) && !d) return false;
          if (a && d < a) return false;
          if (b && d > b) return false;
        } else {
          const n = v === null || v === undefined ? NaN : Number(v);
          const lo = this.min[f.key], hi = this.max[f.key];
          if ((lo != null || hi != null) && isNaN(n)) return false;
          if (lo != null && n < lo) return false;
          if (hi != null && n > hi) return false;
        }
      }
      return (this.cfg.quickChecks ?? []).every((c, i) => !this.checks[i] || c.test(r));
    });
    if (this.sortKey) {
      const f = this.cfg.fields.find(x => x.key === this.sortKey)!;
      const dir = this.sortDir === 'asc' ? 1 : -1;
      out = [...out].sort((a, b) => {
        const x = this.sortVal(a, f), y = this.sortVal(b, f);
        return (x < y ? -1 : x > y ? 1 : 0) * dir;
      });
    }
    return out;
  }

  img(p?: string | null) { return this.api.img(p); }

  get usesCalculatedPricing(): boolean {
    return this.cfg.endpoint === 'commands' &&
      (this.isNew || this.editing?.createdByAdminRole === 'Owner' || this.editing?.createdByAdminRole === 'Viewer');
  }
  private get selectedProduct(): any | null {
    if (this.cfg.endpoint !== 'commands') return null;
    return (this.lookups.products ?? []).find(item =>
      (item.id ?? item.Id) === this.editing?.productId
    ) ?? null;
  }
  get calculatedTotal(): number {
    const product = this.selectedProduct;
    const quantity = Number(this.editing?.quantity);
    if (!product || !Number.isFinite(quantity) || quantity < 0) return 0;
    return Number(product.price ?? product.Price ?? 0) * quantity;
  }
  get minimumDeposit(): number {
    const total = this.usesCalculatedPricing ? this.calculatedTotal : Number(this.editing?.total);
    if (!Number.isFinite(total) || total < 0) return 0;
    return Math.ceil((Math.round(total * 100) * 40) / 10000);
  }

  options(f: Field): Option[] {
    if (f.key === 'status' || f.key === 'paymentStatus') {
      const values = f.key === 'status'
        ? ['Pending', 'Processing', 'Shipped', 'Delivered', 'Cancelled']
        : ['Unpaid', 'Payment submitted', 'Deposit paid', 'Paid in full'];
      return values.map(value => ({ value, label: this.t(`${f.key === 'status' ? 'status' : 'payment'}.${value}`) }));
    }
    if (f.options) return f.options;
    const wanted = (f.lookupLabel ?? 'name').split(',').map(k => k.trim());
    const get = (x: any, k: string) => x[k] ?? x[k.charAt(0).toUpperCase() + k.slice(1)];
    return (this.lookups[f.lookup!] ?? []).map(x => {
      const id = x.id ?? x.Id;
      let label = wanted.map(k => get(x, k)).filter(Boolean).join(' · ');
      if (!label) {
        label = ['name', 'label', 'title', 'model', 'fullName'].map(k => get(x, k)).find(Boolean)
          ?? (Object.values(x).find(v => typeof v === 'string') as string)
          ?? String(id);
      }
      return { value: id, label };
    });
  }

  label(row: any, f: Field): string {
    if (f.displayKey && row[f.displayKey]) return String(row[f.displayKey]);
    const v = row[f.key];
    if (f.key === 'status' && v) return this.t(`status.${v}`);
    if (f.key === 'paymentStatus' && v) return this.t(`payment.${v}`);
    if (f.key === 'role' && v) return this.t(`admin.${String(v).toLowerCase()}`);
    return f.type === 'select' ? this.optionLabel(this.options(f).find(o => o.value === v)?.label ?? '') : v ?? '';
  }

  /** Configured choices such as "common.yes" are translation keys; choices built from data are plain text. */
  optionLabel(label: string): string {
    return /^[a-z][a-z0-9]*(\.[a-zA-Z][\w]*)+$/.test(label) ? this.t(label) : label;
  }

  customerName(row: any): string {
    const field = this.cfg.fields.find(f => f.key === 'customerId');
    return String(row.customerName || (field ? this.label(row, field) : '') || this.t('common.unassignedCustomer'));
  }

  canEditRow(row: any): boolean {
    return this.canEdit && (!this.cfg.canEditRow || this.cfg.canEditRow(row));
  }

  canDeleteRow(row: any): boolean {
    return this.canEdit && (!this.cfg.canDeleteRow || this.cfg.canDeleteRow(row));
  }

  setView(view: 'table' | 'cards'): void {
    this.viewMode = view;
    this.saveViewPreferences();
  }

  setDensity(density: 'comfortable' | 'compact'): void {
    this.density = density;
    this.saveViewPreferences();
  }

  toggleColumn(key: string): void {
    if (this.cfg.endpoint === 'commands' && key === 'customizeName') return;
    this.visibleKeys = this.visibleKeys.includes(key)
      ? this.visibleKeys.filter(k => k !== key)
      : [...this.visibleKeys, key];
    this.saveViewPreferences();
  }

  resetColumns(): void {
    this.visibleKeys = this.listFields.map(f => f.key);
    this.saveViewPreferences();
  }

  exportCsv(): void {
    if (!this.filtered.length) return;
    const fields = this.visibleListFields;
    const lines = [fields.map(f => this.csvCell(this.t(f.label))).join(',')];
    for (const row of this.filtered) {
      lines.push(fields.map(f => this.csvCell(this.label(row, f))).join(','));
    }
    const blob = new Blob([lines.join('\r\n')], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = `${this.cfg.endpoint}-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }

  openNew(): void {
    if (!this.canCreate) return;
    this.editing = {};
    this.isNew = true;
    for (const f of this.cfg.fields) {
      if (f.defaultValue !== undefined) this.editing[f.key] = f.defaultValue;
    }
    for (const f of this.formFields) {
      if (this.editing[f.key] !== undefined) continue;
      if (f.type === 'date') this.editing[f.key] = new Date().toISOString().slice(0, 10);
      else if (f.type === 'select' && f.options) this.editing[f.key] = f.options[0].value;
      else if (f.type === 'select') this.editing[f.key] = null;
    }
    this.viewOnly = false;
    this.error = '';
    this.draftModels = this.cfg.endpoint === 'product-groups' ? [this.emptyModel()] : [];
    this.lockBody();
  }

  private emptyModel(): any {
    return {
      imageUrl: null, model: '', colorId: null, sizeId: null,
      price: null, releaseDate: new Date().toISOString().slice(0, 10), description: ''
    };
  }

  /** The product form doubles as a model form: the owner files several models while creating the product. */
  get filesModels(): boolean { return this.cfg.endpoint === 'product-groups' && this.isNew; }

  addModel(): void { this.draftModels.push(this.emptyModel()); }

  removeModel(index: number): void { this.draftModels.splice(index, 1); }

  lookupOptions(name: string): Option[] {
    return (this.lookups[name] ?? []).map(item => ({
      value: item.id ?? item.Id,
      label: String(item.name ?? item.Name ?? item.id ?? item.Id)
    }));
  }

  onModelFile(ev: Event, model: any): void {
    const file = (ev.target as HTMLInputElement).files?.[0];
    if (!file) return;
    this.uploading = true;
    this.error = '';
    this.api.upload(file).subscribe({
      next: r => { model.imageUrl = r.url; this.uploading = false; },
      error: () => { this.error = this.t('common.uploadFailed'); this.uploading = false; }
    });
  }

  onSelectChange(field: Field, value: any): void {
    // A model under a product takes that product's category, so the two lists cannot disagree.
    if (this.cfg.endpoint === 'products' && field.key === 'productGroupId') {
      const product = value == null ? null : (this.lookups['product-groups'] ?? []).find(item =>
        (item.id ?? item.Id) === value);
      if (product) this.editing.genreId = product.genreId ?? product.GenreId ?? this.editing.genreId;
      return;
    }
    if (this.cfg.endpoint !== 'commands' || !this.usesCalculatedPricing || field.key !== 'productId') return;
    const product = value == null ? null : (this.lookups.products ?? []).find(item =>
      (item.id ?? item.Id) === value
    );
    this.editing.model = product?.model ?? product?.Model ?? '';
    this.editing.genreId = product?.genreId ?? product?.GenreId ?? null;
    this.editing.colorId = product?.colorId ?? product?.ColorId ?? null;
    this.editing.sizeId = product?.sizeId ?? product?.SizeId ?? null;
    this.editing.imageUrl = product?.imageUrl ?? product?.ImageUrl ?? null;
  }

  isProductDetail(key: string): boolean {
    return this.cfg.endpoint === 'commands' &&
      ['genreId', 'colorId', 'sizeId', 'imageUrl'].includes(key);
  }

  openNewCustomer(): void {
    if (this.cfg.endpoint !== 'commands' || !this.isNew || this.creatingCustomer) return;
    this.customerReturnFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    this.customerDraft = { fullName: '', email: '', phone: '', address: '' };
    this.customerError = '';
    this.creatingCustomer = true;
    setTimeout(() => document.getElementById('newCustomerFullName')?.focus(), 0);
  }

  closeCustomer(): void {
    if (this.savingCustomer) return;
    this.creatingCustomer = false;
    this.customerError = '';
    const returnFocus = this.customerReturnFocus;
    this.customerReturnFocus = null;
    setTimeout(() => {
      if (returnFocus?.isConnected) returnFocus.focus();
    }, 0);
  }

  saveCustomer(): void {
    if (this.savingCustomer) return;
    this.savingCustomer = true;
    this.customerError = '';
    this.api.create('customers', {
      fullName: this.customerDraft.fullName.trim(),
      email: this.customerDraft.email.trim(),
      phone: this.customerDraft.phone.trim(),
      address: this.customerDraft.address.trim()
    }).subscribe({
      next: customer => {
        this.savingCustomer = false;
        const customerId = customer.id ?? customer.Id;
        this.lookups.customers = [
          ...(this.lookups.customers ?? []).filter(item => (item.id ?? item.Id) !== customerId),
          customer
        ];
        this.editing.customerId = customerId;
        this.editing.customerName = customer.fullName;
        this.editing.customerEmail = customer.email;
        this.editing.customerPhone = customer.phone;
        if (!String(this.editing.deliveryAddress ?? '').trim() && customer.address)
          this.editing.deliveryAddress = customer.address;
        this.closeCustomer();
        setTimeout(() => {
          const product = document.getElementById('productId');
          product?.focus({ preventScroll: true });
          product?.scrollIntoView({ block: 'center' });
        }, 0);
      },
      error: error => {
        this.savingCustomer = false;
        const body = error.error;
        const rawDetail = typeof body === 'string' ? body
          : body?.errors ? JSON.stringify(body.errors)
          : body?.detail ?? body?.title ?? '';
        const detail = this.language.apiMessage(rawDetail);
        this.customerError = this.t('common.saveFailed', { item: this.t('admin.customer'), detail });
      }
    });
  }

  openView(row: any): void {
    this.editing = { ...row };
    this.isNew = false;
    this.viewOnly = true;
    this.error = '';
    this.lockBody();
  }

  openEdit(row: any): void {
    if (!this.canEditRow(row)) return;
    this.editing = { ...row };
    this.isNew = false;
    for (const f of this.formFields) {
      if (f.type === 'date' && this.editing[f.key]) this.editing[f.key] = String(this.editing[f.key]).slice(0, 10);
    }
    this.viewOnly = false;
    this.error = '';
    this.lockBody();
  }

  @HostListener('document:keydown.escape')
  close(): void {
    if (this.creatingCustomer) {
      this.closeCustomer();
      return;
    }
    this.editing = null;
    this.draftModels = [];
    this.error = '';
    this.filtersOpen = false;
    this.unlockBody();
  }

  onFile(ev: Event, f: Field): void {
    const file = (ev.target as HTMLInputElement).files?.[0];
    if (!file) return;
    this.uploading = true;
    this.error = '';
    this.api.upload(file).subscribe({
      next: r => { this.editing[f.key] = r.url; this.uploading = false; },
      error: () => { this.error = this.t('common.uploadFailed'); this.uploading = false; }
    });
  }

  save(): void {
    if (this.viewOnly || (this.isNew ? !this.canCreate : !this.canEditRow(this.editing))) return;
    this.saving = true;
    if (this.cfg.endpoint === 'commands') {
      if (this.usesCalculatedPricing) this.editing.total = this.calculatedTotal;
      const deposit = Number(this.editing.depositAmount);
      if (!Number.isFinite(deposit) || deposit < this.minimumDeposit) {
        this.saving = false;
        this.error = this.t('api.depositMinimum');
        return;
      }
    }
    const payload: any = {};
    for (const f of this.formFields) payload[f.key] = this.editing[f.key];
    if (this.filesModels) {
      payload.models = this.draftModels
        .filter(model => String(model.model ?? '').trim())
        .map(model => ({
          model: String(model.model).trim(), colorId: model.colorId, sizeId: model.sizeId,
          price: Number(model.price), releaseDate: model.releaseDate || null,
          imageUrl: model.imageUrl || null, description: String(model.description ?? '').trim() || null
        }));
    }
    const req = this.isNew
      ? this.api.create(this.cfg.endpoint, payload)
      : this.api.update(this.cfg.endpoint, this.editing.id, payload);
    req.subscribe({
      next: () => { this.saving = false; this.close(); this.load(); },
      error: e => {
        this.saving = false;
        const b = e.error;
        const rawDetail = typeof b === 'string' ? b
          : b?.errors ? JSON.stringify(b.errors)
          : b?.detail ?? b?.title ?? '';
        const detail = this.language.apiMessage(rawDetail);
        this.error = this.t('common.saveFailed', { item: this.singular, detail });
      }
    });
  }

  runAction(action: RowAction, row: any): void {
    if (!this.canEdit || this.actionBusy) return;
    if (action.confirm && !confirm(this.t(action.confirm))) return;
    this.actionBusy = `${row.id}:${action.path}`;
    this.error = '';
    this.api.create(`${this.cfg.endpoint}/${row.id}/${action.path}`, action.body?.(row) ?? {}).pipe(
      finalize(() => (this.actionBusy = ''))
    ).subscribe({
      next: () => this.load(),
      error: error => (this.error = typeof error.error === 'string' && error.error
        ? this.language.apiMessage(error.error)
        : this.t('common.actionFailed'))
    });
  }

  openLink(href: string): void {
    window.location.href = href;
  }

  remove(row: any): void {
    if (!this.canDeleteRow(row)) return;
    if (!confirm(this.t('common.deleteConfirm', { item: this.singular }))) return;
    this.api.remove(this.cfg.endpoint, row.id).subscribe({
      next: () => this.load(),
      error: e => (this.error = typeof e.error === 'string' && e.error
        ? this.language.apiMessage(e.error)
        : this.t('common.deleteFailed', { item: this.singular }))
    });
  }

  private get storageKey(): string {
    return `charm_admin_view_${this.auth.username || 'default'}_${this.cfg.endpoint}`;
  }

  private loadViewPreferences(): void {
    const defaults = this.listFields.map(f => f.key);
    this.visibleKeys = defaults;
    try {
      const saved = JSON.parse(localStorage.getItem(this.storageKey) || '{}');
      const valid = Array.isArray(saved.visibleKeys)
        ? saved.visibleKeys.filter((key: string) => defaults.includes(key))
        : [];
      this.visibleKeys = valid.length ? valid : defaults;
      this.viewMode = saved.viewMode === 'cards' ? 'cards' : 'table';
      this.density = saved.density === 'compact' ? 'compact' : 'comfortable';
    } catch {
      this.viewMode = 'table';
      this.density = 'comfortable';
    }
  }

  private saveViewPreferences(): void {
    try {
      localStorage.setItem(this.storageKey, JSON.stringify({
        visibleKeys: this.visibleKeys,
        viewMode: this.viewMode,
        density: this.density
      }));
    } catch {
      return;
    }
  }

  private csvCell(value: any): string {
    let text = String(value ?? '');
    if (/^[=+\-@]/.test(text)) text = `'${text}`;
    return `"${text.replace(/"/g, '""')}"`;
  }

  private lockBody(): void {
    this.previousBodyOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
  }

  private unlockBody(): void {
    document.body.style.overflow = this.previousBodyOverflow;
  }
}
