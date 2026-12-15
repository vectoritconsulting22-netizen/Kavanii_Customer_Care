// Growth → Leads & prospects → Forms: website forms built from a fixed set of questions, their embed code and
// submissions. Every submission becomes a lead (the same capture as the website lead form).
import { useState, type FormEvent } from "react";
import { errorMessage, formatDate } from "../api";
import {
  createForm,
  getForm,
  getFormSubmissions,
  getForms,
  updateForm,
  type FormInput,
  type FormList,
  type LeadForm,
} from "./marketingFormsApi";
import { getPrograms } from "./marketingStudioApi";
import { EmptyState, ErrorText, Skeleton, useLoad } from "./marketingShared";

const emptyInput = (): FormInput => ({
  name: "",
  type: "demo-request",
  active: true,
  fields: [
    { key: "name", required: true },
    { key: "email", required: true },
  ],
  consentEmailText: "",
  consentSmsText: "",
  thanksMessage: "",
  redirectUrl: "",
  tag: "",
  campaignId: null,
  captcha: false,
});

const toInput = (f: LeadForm): FormInput => ({
  name: f.name,
  type: f.type,
  active: f.active,
  fields: f.fields,
  consentEmailText: f.consentEmailText ?? "",
  consentSmsText: f.consentSmsText ?? "",
  thanksMessage: f.thanksMessage,
  redirectUrl: f.redirectUrl ?? "",
  tag: f.tag ?? "",
  campaignId: f.campaignId,
  captcha: f.captcha,
});

export function FormsTab({ manage, id }: { manage: boolean; id?: string }) {
  if (id === "new") return <FormEditor manage={manage} />;
  if (id) return <FormView manage={manage} id={id} />;
  return <FormsList manage={manage} />;
}

function FormsList({ manage }: { manage: boolean }) {
  const list = useLoad(() => getForms(), []);
  return (
    <section aria-labelledby="mkt-forms">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-forms">Forms</h2>
          <p className="small muted">
            Forms for the website: demo requests, guide downloads, webinars and
            contact. Each submission becomes a lead.
          </p>
        </div>
        {manage && (
          <a className="button" href="#/marketing/forms/new">
            New form
          </a>
        )}
      </div>
      <ErrorText error={list.error} />
      {!list.data && !list.error && (
        <Skeleton rows={3} variant="table" label="Loading forms…" />
      )}
      {list.data?.items.length === 0 && (
        <EmptyState
          icon="inbox"
          title="No forms yet"
          text="Make one, then paste its embed code into a page of the website."
        />
      )}
      {list.data && list.data.items.length > 0 && (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Form</th>
              <th scope="col">Type</th>
              <th scope="col">Submissions</th>
              <th scope="col">Last submission</th>
              <th scope="col">Status</th>
            </tr>
          </thead>
          <tbody>
            {list.data.items.map((f) => (
              <tr key={f.id}>
                <td data-label="Form">
                  <a href={`#/marketing/forms/${f.id}`}>{f.name}</a>
                </td>
                <td data-label="Type">{f.typeLabel}</td>
                <td data-label="Submissions">{f.submissions}</td>
                <td data-label="Last submission">
                  {f.lastSubmissionUtc ? formatDate(f.lastSubmissionUtc) : "—"}
                </td>
                <td data-label="Status">
                  {f.active ? "Taking submissions" : "Off"}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function FormView({ manage, id }: { manage: boolean; id: string }) {
  const detail = useLoad(() => getForm(id), [id]);
  const subs = useLoad(() => getFormSubmissions(id), [id]);
  const [editing, setEditing] = useState(false);
  if (detail.error && !detail.data) return <ErrorText error={detail.error} />;
  if (!detail.data) return <Skeleton rows={4} label="Loading the form…" />;
  const f = detail.data.form;
  if (editing)
    return (
      <FormEditor
        manage={manage}
        form={f}
        onDone={() => {
          setEditing(false);
          detail.reload();
        }}
      />
    );
  return (
    <section aria-labelledby="mkt-form-name">
      <a className="gx-back" href="#/marketing/forms">
        All forms
      </a>
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-form-name">{f.name}</h2>
          <p className="small muted">
            {f.typeLabel}. {f.active ? "Taking submissions." : "Switched off."}{" "}
            {f.submissions} submission
            {f.submissions === 1 ? "" : "s"}.
          </p>
        </div>
        {manage && (
          <button
            type="button"
            className="secondary"
            onClick={() => setEditing(true)}
          >
            Edit
          </button>
        )}
      </div>
      <div className="card">
        <h3>Embed code</h3>
        <p className="small muted">
          Paste this where the form should appear. Only the websites allowed
          under Support, Website chat can send it.
        </p>
        <pre className="small" style={{ whiteSpace: "pre-wrap" }}>
          {detail.data.embed}
        </pre>
        <p className="small">
          Hosted page: <a href={detail.data.pageUrl}>{detail.data.pageUrl}</a>
        </p>
      </div>
      <div className="card">
        <h3>Settings</h3>
        <ul className="small">
          <li>
            Questions:{" "}
            {f.fields
              .map((q) => q.key + (q.required ? " (required)" : ""))
              .join(", ")}
          </li>
          <li>Email consent box: {f.consentEmailText ?? "none"}</li>
          <li>SMS consent box: {f.consentSmsText ?? "none"}</li>
          <li>
            After sending:{" "}
            {f.redirectUrl ? `go to ${f.redirectUrl}` : f.thanksMessage}
          </li>
          <li>Tag added with email consent: {f.tag ?? "none"}</li>
          <li>Campaign: {f.campaignName ?? "none"}</li>
          <li>Captcha: {f.captcha ? "required" : "off"}</li>
        </ul>
      </div>
      <div className="card">
        <h3>Submissions</h3>
        <ErrorText error={subs.error} />
        {subs.data?.items.length === 0 && (
          <p className="small muted">No submissions yet.</p>
        )}
        {subs.data && subs.data.items.length > 0 && (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">Lead</th>
                <th scope="col">Email</th>
                <th scope="col">Agreed to</th>
              </tr>
            </thead>
            <tbody>
              {subs.data.items.map((s) => (
                <tr key={s.id}>
                  <td data-label="When">{formatDate(s.submittedUtc)}</td>
                  <td data-label="Lead">
                    <a href={`#/marketing/leads/${s.leadId}`}>
                      {s.contactName ?? s.practiceName ?? "Lead"}
                    </a>
                  </td>
                  <td data-label="Email">{s.contactEmail ?? "—"}</td>
                  <td data-label="Agreed to">
                    {[s.emailConsent && "email", s.smsConsent && "SMS"]
                      .filter(Boolean)
                      .join(" and ") || "nothing"}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {subs.data && subs.data.total > subs.data.items.length && (
          <p className="small muted">
            Showing the latest {subs.data.items.length} of {subs.data.total}.
          </p>
        )}
      </div>
    </section>
  );
}

function FormEditor({
  manage,
  form,
  onDone,
}: {
  manage: boolean;
  form?: LeadForm;
  onDone?: () => void;
}) {
  const meta = useLoad<FormList>(() => getForms(), []);
  const programs = useLoad(() => getPrograms().then((r) => r.items), []);
  const [input, setInput] = useState<FormInput>(
    form ? toInput(form) : emptyInput(),
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  if (!manage)
    return <ErrorText error="You can look at forms but not change them." />;
  const set = <K extends keyof FormInput>(k: K, v: FormInput[K]) =>
    setInput((x) => ({ ...x, [k]: v }));
  const asked = (key: string) => input.fields.find((f) => f.key === key);
  const toggle = (key: string, on: boolean) =>
    set(
      "fields",
      on
        ? [...input.fields, { key, required: false }]
        : input.fields.filter((f) => f.key !== key),
    );
  const require = (key: string, required: boolean) =>
    set(
      "fields",
      input.fields.map((f) => (f.key === key ? { ...f, required } : f)),
    );

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const saved = form
        ? await updateForm(form.id, input)
        : await createForm(input);
      if (onDone) onDone();
      else window.location.hash = `#/marketing/forms/${saved.id}`;
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="mkt-form-edit">
      <a
        className="gx-back"
        href={form ? `#/marketing/forms/${form.id}` : "#/marketing/forms"}
        onClick={onDone}
      >
        {form ? "Back to the form" : "All forms"}
      </a>
      <h2 id="mkt-form-edit">{form ? "Edit form" : "New form"}</h2>
      <form className="card" onSubmit={save}>
        <div className="field">
          <label htmlFor="frm-name">Name</label>
          <input
            id="frm-name"
            required
            maxLength={100}
            value={input.name}
            onChange={(e) => set("name", e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="frm-type">Type</label>
          <select
            id="frm-type"
            value={input.type}
            onChange={(e) => set("type", e.target.value)}
          >
            {(meta.data?.types ?? [{ key: input.type, label: input.type }]).map(
              (t) => (
                <option key={t.key} value={t.key}>
                  {t.label}
                </option>
              ),
            )}
          </select>
        </div>
        <fieldset>
          <legend>Questions</legend>
          {(meta.data?.fields ?? []).map((q) => (
            <div className="row" key={q.key}>
              <label>
                <input
                  type="checkbox"
                  checked={!!asked(q.key)}
                  onChange={(e) => toggle(q.key, e.target.checked)}
                />{" "}
                {q.label}
              </label>
              {asked(q.key) && (
                <label className="small">
                  <input
                    type="checkbox"
                    checked={asked(q.key)!.required}
                    onChange={(e) => require(q.key, e.target.checked)}
                  />{" "}
                  Required
                </label>
              )}
            </div>
          ))}
          <p className="small muted">
            Ask for an email or a phone number so we can reply.
          </p>
        </fieldset>
        <fieldset>
          <legend>Consent</legend>
          <div className="field">
            <label htmlFor="frm-ce">Email marketing tick box wording</label>
            <input
              id="frm-ce"
              maxLength={300}
              value={input.consentEmailText}
              placeholder="Leave empty for no tick box"
              onChange={(e) => set("consentEmailText", e.target.value)}
            />
          </div>
          <div className="field">
            <label htmlFor="frm-cs">SMS marketing tick box wording</label>
            <input
              id="frm-cs"
              maxLength={300}
              value={input.consentSmsText}
              placeholder="Leave empty for no tick box"
              onChange={(e) => set("consentSmsText", e.target.value)}
            />
          </div>
          <p className="small muted">
            Consent is recorded only when the person ticks the box.
          </p>
        </fieldset>
        <div className="field">
          <label htmlFor="frm-thanks">Thank-you message</label>
          <input
            id="frm-thanks"
            maxLength={300}
            value={input.thanksMessage}
            placeholder="Thanks. We'll be in touch soon."
            onChange={(e) => set("thanksMessage", e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="frm-redirect">Redirect address (optional)</label>
          <input
            id="frm-redirect"
            type="url"
            maxLength={500}
            value={input.redirectUrl}
            placeholder="https://"
            onChange={(e) => set("redirectUrl", e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="frm-tag">Tag (optional)</label>
          <input
            id="frm-tag"
            maxLength={60}
            value={input.tag}
            onChange={(e) => set("tag", e.target.value)}
          />
          <p className="small muted">
            Added to people who tick email consent. Sequences that enrol by this
            tag pick them up.
          </p>
        </div>
        <div className="field">
          <label htmlFor="frm-campaign">Campaign (optional)</label>
          <select
            id="frm-campaign"
            value={input.campaignId ?? ""}
            onChange={(e) => set("campaignId", e.target.value || null)}
          >
            <option value="">None</option>
            {(programs.data ?? []).map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
        </div>
        <fieldset>
          <legend>Spam protection</legend>
          <label>
            <input
              type="checkbox"
              checked={input.captcha}
              disabled={!input.captcha && meta.data?.captchaReady === false}
              onChange={(e) => set("captcha", e.target.checked)}
            />{" "}
            Require a captcha
          </label>
          <p className="small muted">
            {meta.data?.captchaReady === false ? (
              <>
                {input.captcha
                  ? "The captcha keys have been removed, so this form isn't showing a check right now. "
                  : "Captcha isn't set up yet. "}
                Add the Cloudflare Turnstile keys in{" "}
                <a href="#/settings">Admin → Settings → Captcha</a>.
              </>
            ) : (
              "People complete a Cloudflare Turnstile check before they can send the form. Most never see a puzzle. Every form also has a hidden field and a minimum fill time."
            )}
          </p>
        </fieldset>
        <label>
          <input
            type="checkbox"
            checked={input.active}
            onChange={(e) => set("active", e.target.checked)}
          />{" "}
          Active
        </label>
        <ErrorText error={error} />
        <div className="row">
          <button type="submit" disabled={busy}>
            {busy ? "Saving…" : "Save form"}
          </button>
        </div>
      </form>
    </section>
  );
}
