import { Component, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { CountryService } from './country.service';
import { TranslatePipe } from './translate.pipe';

@Component({
  selector: 'app-country-switcher',
  standalone: true,
  imports: [FormsModule, TranslatePipe],
  template: `
    @if (countries.showSwitcher()) {
      <div class="country-switch">
        <label class="sr-only" for="country">{{ 'country.label' | translate }}</label>
        <select id="country" name="country" [ngModel]="countries.current()?.id" (ngModelChange)="pick($event)">
          @for (country of countries.visible(); track country.id) {
            <option [value]="country.id">{{ country.name }} · {{ country.currency }}</option>
          }
        </select>
      </div>
    }
  `
})
export class CountrySwitcherComponent {
  countries = inject(CountryService);

  pick(id: string): void {
    this.countries.select(id);
  }
}
