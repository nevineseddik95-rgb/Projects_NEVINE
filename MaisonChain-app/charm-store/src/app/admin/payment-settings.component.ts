import { Component, OnInit, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../core/api.service';
import { LanguageService } from '../core/language.service';
import { TranslatePipe } from '../core/translate.pipe';

interface PaymentSettingsPayload { mvolaNumber: string; instructions: string; }

@Component({
  selector: 'app-payment-settings',
  standalone: true,
  imports: [FormsModule, TranslatePipe],
  template: `
    <header class="page-head">
      <h1>{{ 'payment.title' | translate }}</h1>
      <p class="muted">{{ 'payment.subtitle' | translate }}</p>
    </header>

    @if (loading) {
      <p class="muted">{{ 'common.loading' | translate }}</p>
    } @else {
      @if (error) { <p class="alert" role="alert">{{ error }}</p> }
      @if (saved) { <p class="notice" role="status">{{ 'payment.saved' | translate }}</p> }

      <section class="card">
        <form #form="ngForm" (ngSubmit)="save()">
          <div class="field">
            <label for="mvolaNumber">{{ 'payment.mvolaNumber' | translate }}</label>
            <input id="mvolaNumber" name="mvolaNumber" type="tel" autocomplete="off"
                   [(ngModel)]="mvolaNumber" required minlength="8" maxlength="32" (ngModelChange)="saved = false">
            <p class="hint">{{ 'payment.numberHint' | translate }}</p>
          </div>
          <div class="field">
            <label for="instructions">{{ 'payment.instructions' | translate }}</label>
            <textarea id="instructions" name="instructions" rows="4" maxlength="600"
                      [(ngModel)]="instructions" (ngModelChange)="saved = false"></textarea>
            <p class="hint">{{ 'payment.instructionsHint' | translate: { token: '{number}' } }}</p>
          </div>
          <div class="payment-actions">
            <button class="btn" type="submit" [disabled]="form.invalid || form.pristine || saving">
              {{ saving ? ('common.saving' | translate) : ('common.save' | translate) }}
            </button>
          </div>
        </form>
      </section>
    }
  `
})
export class PaymentSettingsComponent implements OnInit {
  private api = inject(ApiService);
  private language = inject(LanguageService);

  mvolaNumber = '';
  instructions = '';
  loading = true;
  saving = false;
  saved = false;
  error = '';

  ngOnInit(): void { this.load(); }

  load(): void {
    this.loading = true;
    this.error = '';
    this.api.paymentSettings<PaymentSettingsPayload>().subscribe({
      next: settings => {
        this.mvolaNumber = settings.mvolaNumber ?? '';
        this.instructions = settings.instructions ?? '';
        this.loading = false;
      },
      error: () => {
        this.error = this.language.t('common.loadFailed');
        this.loading = false;
      }
    });
  }

  save(): void {
    this.saving = true;
    this.error = '';
    this.api.savePaymentSettings({ mvolaNumber: this.mvolaNumber, instructions: this.instructions }).subscribe({
      next: settings => {
        this.saving = false;
        this.mvolaNumber = settings.mvolaNumber ?? this.mvolaNumber;
        this.instructions = settings.instructions ?? this.instructions;
        this.saved = true;
      },
      error: response => {
        this.saving = false;
        this.error = this.language.apiMessage(this.messageOf(response));
      }
    });
  }

  private messageOf(response: any): string {
    const error = response?.error;
    if (typeof error === 'string') return error;
    return error?.message ?? response?.message ?? '';
  }
}
