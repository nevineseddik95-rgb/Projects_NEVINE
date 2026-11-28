import { Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { SeoService } from './core/seo.service';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet],
  template: `
    <router-outlet />
    <footer class="app-watermark">By Nevine Seddik</footer>
  `,
  styles: [`
    .app-watermark {
      position: fixed;
      z-index: 100;
      left: 50%;
      bottom: max(.1rem, env(safe-area-inset-bottom));
      transform: translateX(-50%);
      pointer-events: none;
      white-space: nowrap;
      padding: .05rem .5rem;
      border-radius: 999px;
      background: rgba(248, 243, 248, .92);
      color: var(--muted);
      font: 600 .7rem var(--body);
    }
  `]
})
export class AppComponent {
  private readonly seo = inject(SeoService);
}
