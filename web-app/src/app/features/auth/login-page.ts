import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { AuthStore } from '../../core/auth/auth.store';

@Component({
  selector: 'app-login-page',
  imports: [ReactiveFormsModule],
  template: `
    <main class="login-frame">
      <section class="login-panel" aria-labelledby="login-title">
        <a class="brand" href="/login"><span class="brand-mark" aria-hidden="true">T</span>triagent</a>
        <p class="eyebrow">SUPPORT OPERATIONS</p>
        <h1 id="login-title">Welcome back</h1>
        <p class="intro">Sign in to your workspace to review tickets and agent activity.</p>
        <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
          <label>Workspace slug<input formControlName="tenantSlug" autocomplete="organization" required><small>Provided by your administrator</small></label>
          <label>Email<input type="email" formControlName="email" autocomplete="username" required></label>
          <label>Password<input type="password" formControlName="password" autocomplete="current-password" required></label>
          @if (message()) { <p class="form-error" role="alert">{{ message() }}</p> }
          <button class="submit-button" type="submit" [disabled]="form.invalid || auth.busy()">{{ auth.busy() ? 'Signing in…' : 'Sign in' }}</button>
        </form>
        <p class="secure-note"><span aria-hidden="true">●</span> Your workspace is isolated to the tenant in your sign-in.</p>
      </section>
      <aside class="login-aside" aria-label="About Triagent">
        <div class="aside-orbit" aria-hidden="true"><span></span><span></span><span></span></div>
        <p class="eyebrow">ONE CLEAR VIEW</p><h2>Support work,<br>with the right<br>checks in place.</h2>
        <p>Bring customer context, agent actions, and human approvals into one calm workspace.</p>
        <div class="aside-foot">Triagent <span>·</span> Support operations</div>
      </aside>
    </main>
  `,
  styles: [`
    :host { display:block; min-height:100vh; background:var(--app-bg); color:var(--text-primary); }
    .login-frame { min-height:100vh; display:grid; grid-template-columns:minmax(340px,520px) minmax(300px,1fr); max-width:1240px; margin:0 auto; padding:3rem; align-items:center; gap:clamp(3rem,10vw,9rem); }
    .login-panel { width:100%; max-width:390px; justify-self:center; }
    .brand { display:flex; align-items:center; gap:.7rem; color:var(--text-primary); font-size:1.1rem; font-weight:700; text-decoration:none; margin-bottom:3.5rem; }
    .brand-mark { display:grid; place-items:center; width:2rem; height:2rem; border-radius:.55rem; color:#071a1b; background:var(--accent); }
    .eyebrow { margin:0 0 .75rem; color:var(--accent); font-size:.68rem; font-weight:700; letter-spacing:.13em; }
    h1 { margin:0; font-size:2rem; letter-spacing:-.045em; }.intro { margin:.65rem 0 2rem; color:var(--text-secondary); line-height:1.55; font-size:.9rem; }
    form { display:grid; gap:.85rem; } label { display:grid; gap:.35rem; color:var(--text-secondary); font-size:.76rem; font-weight:600; } label input { width:100%; min-height:2.8rem; box-sizing:border-box; padding:.6rem .7rem; border:1px solid var(--border); border-radius:.45rem; background:var(--surface); color:var(--text-primary); font:inherit; } label input:focus-visible { outline:2px solid var(--accent); outline-offset:2px; } label small { color:var(--text-muted); font-size:.68rem; font-weight:400; }.submit-button { width:100%; height:3rem; margin-top:.3rem; border:0; border-radius:.45rem; background:var(--accent); color:#071a1b; font:inherit; font-size:.86rem; font-weight:700; cursor:pointer; }.submit-button:disabled { opacity:.6; cursor:wait; }
    .form-error { color:var(--danger); margin:0; font-size:.82rem; }.secure-note { margin-top:1.3rem; color:var(--text-muted); font-size:.73rem; }.secure-note span { color:var(--good); margin-right:.35rem; }
    .login-aside { position:relative; overflow:hidden; min-height:500px; display:flex; flex-direction:column; justify-content:flex-end; padding:3rem; border:1px solid var(--border); border-radius:.9rem; background:linear-gradient(145deg,var(--surface-raised),var(--surface)); }
    .login-aside h2 { position:relative; z-index:1; margin:0; font-size:clamp(2.4rem,5vw,4.2rem); line-height:1.03; letter-spacing:-.06em; }.login-aside>p:not(.eyebrow) { position:relative; z-index:1; max-width:26rem; color:var(--text-secondary); line-height:1.65; }
    .aside-foot { position:relative; z-index:1; margin-top:2rem; color:var(--text-muted); font-size:.76rem; }.aside-foot span { margin:0 .35rem; color:var(--accent); }
    .aside-orbit { position:absolute; width:27rem; height:27rem; top:-5rem; right:-5rem; border:1px solid var(--border); border-radius:50%; }.aside-orbit:before,.aside-orbit:after,.aside-orbit span { content:''; position:absolute; inset:2.5rem; border:1px solid var(--border); border-radius:50%; }.aside-orbit:after { inset:5rem; }.aside-orbit span:nth-child(1) { inset:7.5rem; }.aside-orbit span:nth-child(2) { inset:10rem; }.aside-orbit span:nth-child(3) { inset:12.5rem; background:var(--accent-soft); border-color:transparent; }
    @media(max-width:800px) { .login-frame { grid-template-columns:1fr; padding:2rem 1.25rem; gap:2rem; }.login-aside { display:none; }.brand { margin-bottom:2.5rem; } }
  `]
})
export class LoginPage {
  private readonly builder = inject(FormBuilder);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly auth = inject(AuthStore);
  readonly message = signal<string | null>(null);
  readonly form = this.builder.nonNullable.group({
    tenantSlug: ['', [Validators.required, Validators.pattern(/^[a-z0-9-]{2,64}$/)]],
    email: ['', [Validators.required, Validators.email, Validators.maxLength(254)]],
    password: ['', [Validators.required, Validators.maxLength(256)]],
  });

  async submit(): Promise<void> {
    if (this.form.invalid) return;
    this.message.set(null);
    try {
      await this.auth.login(this.form.getRawValue());
      const returnUrl = this.route.snapshot.queryParamMap.get('returnUrl');
      await this.router.navigateByUrl(returnUrl?.startsWith('/') && !returnUrl.startsWith('//') ? returnUrl : '/dashboard');
    } catch {
      this.message.set('We could not sign you in. Check your workspace and credentials, then try again.');
    }
  }
}
