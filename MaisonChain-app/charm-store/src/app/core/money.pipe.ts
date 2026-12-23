import { Pipe, PipeTransform, inject } from '@angular/core';
import { CountryService } from './country.service';

/** Shop-facing money: follows the country the shopper picked. The admin keeps | kmf. */
@Pipe({ name: 'money', standalone: true, pure: false })
export class MoneyPipe implements PipeTransform {
  private countries = inject(CountryService);

  transform(value: number | string | null | undefined): string {
    return this.countries.format(value);
  }
}
