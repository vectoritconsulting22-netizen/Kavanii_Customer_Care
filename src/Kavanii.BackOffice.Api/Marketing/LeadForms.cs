using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- Entities ----------

public static class LeadFormTypes
{
    public const string Demo = "demo-request";
    public const string Guide = "guide-download";
    public const string Webinar = "webinar";
    public const string Contact = "contact";
    public static readonly string[] All = [Demo, Guide, Webinar, Contact];

    public static string Label(string type) => type switch
    {
        Demo => "Demo request",
        Guide => "Guide download",
        Webinar => "Webinar",
        Contact => "Contact",
        _ => type,
    };

    public static string Button(string type) => type switch
    {
        Demo => "Request a demo",
        Guide => "Get the guide",
        Webinar => "Register",
        _ => "Send message",
    };
}

/// <summary>The fixed, safe set of questions a form can ask. Nothing else can be collected.</summary>
public static class LeadFormFields
{
    public const string Name = "name", Email = "email", Phone = "phone", Practice = "practice", Profession = "profession",
        Practitioners = "practitioners", State = "state", Message = "message";

    public static readonly string[] All = [Name, Email, Phone, Practice, Profession, Practitioners, State, Message];

    public static readonly string[] States = ["ACT", "NSW", "NT", "QLD", "SA", "TAS", "VIC", "WA"];

    public static string Label(string key) => key switch
    {
        Name => "Your name",
        Email => "Email",
        Phone => "Phone",
        Practice => "Practice name",
        Profession => "Profession or specialty",
        Practitioners => "Number of practitioners",
        State => "State",
        Message => "Message",
        _ => key,
    };

    public static string InputType(string key) => key switch
    {
        Email => "email",
        Phone => "tel",
        Practitioners => "number",
        State => "select",
        Message => "textarea",
        _ => "text",
    };
}

public sealed record LeadFormField(string Key, bool Required);

/// <summary>A website form made in the Back Office. Its id is the public key in the embed code.</summary>
public sealed class LeadForm
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>One of <see cref="LeadFormTypes"/>.</summary>
    public string Type { get; set; } = LeadFormTypes.Demo;

    public bool Active { get; set; } = true;

    /// <summary>The questions, in order, as JSON: [{"Key":"email","Required":true}].</summary>
    public string Fields { get; set; } = "[]";

    /// <summary>The wording next to the email marketing tick box. Empty: no box, so no consent is recorded.</summary>
    public string? ConsentEmailText { get; set; }

    /// <summary>The wording next to the SMS marketing tick box. Empty: no box.</summary>
    public string? ConsentSmsText { get; set; }

    public string ThanksMessage { get; set; } = LeadForms.DefaultThanks;

    /// <summary>Where to send people after they submit (https). Empty: show the thank-you message.</summary>
    public string? RedirectUrl { get; set; }

    /// <summary>Added to the person's tags when they tick email consent, which enrols them in sequences for that tag.</summary>
    public string? Tag { get; set; }

    public Guid? CampaignId { get; set; }

    /// <summary>Ask for a captcha (Cloudflare Turnstile) before the form can be sent. Works once the Turnstile keys are set.</summary>
    public bool Captcha { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One person's submission: just the link to the lead, the page and what they ticked. Details live on the lead.</summary>
public sealed class LeadFormSubmission
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FormId { get; set; }
    public Guid LeadId { get; set; }
    public string? PageUrl { get; set; }
    public bool EmailConsent { get; set; }
    public bool SmsConsent { get; set; }
    public DateTime SubmittedUtc { get; set; }
}

public sealed class LeadFormConfiguration : IEntityTypeConfiguration<LeadForm>
{
    public void Configure(EntityTypeBuilder<LeadForm> e)
    {
        e.ToTable("MarketingLeadForm");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.Type).HasMaxLength(20).IsRequired();
        e.Property(x => x.Fields).HasMaxLength(1000).IsRequired();
        e.Property(x => x.ConsentEmailText).HasMaxLength(300);
        e.Property(x => x.ConsentSmsText).HasMaxLength(300);
        e.Property(x => x.ThanksMessage).HasMaxLength(300).IsRequired();
        e.Property(x => x.RedirectUrl).HasMaxLength(500);
        e.Property(x => x.Tag).HasMaxLength(60);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class LeadFormSubmissionConfiguration : IEntityTypeConfiguration<LeadFormSubmission>
{
    public void Configure(EntityTypeBuilder<LeadFormSubmission> e)
    {
        e.ToTable("MarketingLeadFormSubmission");
        e.HasKey(x => x.Id);
        e.Property(x => x.PageUrl).HasMaxLength(500);
        e.HasIndex(x => new { x.FormId, x.SubmittedUtc });
    }
}

// ---------- Rules ----------

public sealed record LeadFormRequest(string? Name, string? Type, bool? Active, List<LeadFormField>? Fields, string? ConsentEmailText,
    string? ConsentSmsText, string? ThanksMessage, string? RedirectUrl, string? Tag, Guid? CampaignId, bool? Captcha = null);

public sealed record PublicFormSubmit(string? Name, string? Email, string? Phone, string? Practice, string? Profession,
    string? Practitioners, string? State, string? Message, bool? EmailConsent, bool? SmsConsent, string? LandingPage,
    string? Referrer, string? UtmSource, string? UtmMedium, string? UtmCampaign, string? UtmTerm, string? UtmContent,
    string? Company, long? ElapsedMs, string? CaptchaToken = null);

public static class LeadForms
{
    public const string DefaultThanks = "Thanks. We'll be in touch soon.";
    public const string PublicPath = "/api/public/forms";
    public const string AuditAction = "marketing.form";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static List<LeadFormField> ReadFields(string? json)
    {
        try { return JsonSerializer.Deserialize<List<LeadFormField>>(json ?? "[]", Json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Why this form can't be saved, or null. Also cleans the fields into <paramref name="fields"/>.</summary>
    public static string? Validate(LeadFormRequest r, out List<LeadFormField> fields)
    {
        fields = [];
        if (MarketingEndpoints.Clean(r.Name, 100) is null) return "Enter a name for the form.";
        if (r.Type is null || !LeadFormTypes.All.Contains(r.Type)) return "Choose demo request, guide download, webinar or contact.";
        foreach (var f in r.Fields ?? [])
        {
            if (f is null || !LeadFormFields.All.Contains(f.Key)) return "Choose questions from the list.";
            if (fields.Any(x => x.Key == f.Key)) return "Each question can only be added once.";
            fields.Add(new LeadFormField(f.Key, f.Required));
        }
        if (fields.Count == 0) return "Add at least one question.";
        if (!fields.Any(f => f.Key is LeadFormFields.Email or LeadFormFields.Phone))
            return "Ask for an email address or a phone number so we can reply.";
        var email = MarketingEndpoints.Clean(r.ConsentEmailText, 300);
        var sms = MarketingEndpoints.Clean(r.ConsentSmsText, 300);
        if (email is not null && !fields.Any(f => f.Key == LeadFormFields.Email)) return "Email marketing consent needs the email question.";
        if (sms is not null && !fields.Any(f => f.Key == LeadFormFields.Phone)) return "SMS marketing consent needs the phone question.";
        if (MarketingEndpoints.Clean(r.RedirectUrl, 500) is { } url &&
            !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
            return "The redirect address must start with https://.";
        if (MarketingEndpoints.Clean(r.Tag, 60) is { } tag && EngageRules.Tag(tag) is null) return "That tag has no letters or digits.";
        return null;
    }

    /// <summary>The wording stored with the consent: the form and the exact words the person agreed to.</summary>
    public static string ConsentSource(LeadForm f, string? text)
    {
        var s = $"website form \"{f.Name}\": {text}";
        return s.Length <= 200 ? s : s[..200];
    }

    /// <summary>The small script a website loads. It reads its own address, so it works from wherever the Back Office is served.</summary>
    public const string EmbedScript = """
        (function(){
        if(window.__kavaniiForms)return;window.__kavaniiForms=1;
        var me=document.currentScript;
        if(!me||!me.src){var all=document.getElementsByTagName('script');for(var i=0;i<all.length;i++){if(/\/api\/public\/forms\/embed\.js/.test(all[i].src||'')){me=all[i];}}}
        if(!me||!me.src)return;
        var base=new URL(me.src).origin,uid=0,cf=null;
        function turnstile(){if(!cf){cf=new Promise(function(ok,no){if(window.turnstile)return ok(window.turnstile);var s=document.createElement('script');s.src='https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';s.async=true;s.onload=function(){ok(window.turnstile);};s.onerror=function(){cf=null;no();};document.head.appendChild(s);});}return cf;}
        function el(tag,attrs,text){var e=document.createElement(tag);for(var k in (attrs||{})){e.setAttribute(k,attrs[k]);}if(text)e.textContent=text;return e;}
        var utmKeys=['utm_source','utm_medium','utm_campaign','utm_term','utm_content'];
        function utms(){var out={},p=new URLSearchParams(location.search);utmKeys.forEach(function(k){var v=p.get(k);if(v)out[k]=v;});return out;}
        function api(path,opts){opts=opts||{};opts.mode='cors';opts.headers=Object.assign({'Content-Type':'application/json','X-Requested-With':'backoffice'},opts.headers||{});return fetch(base+path,opts);}
        function render(host,def){
          host.textContent='';
          var opened=Date.now(),form=el('form',{'class':'kv-form',novalidate:'novalidate'}),ids={};
          var trap=el('div',{'aria-hidden':'true',style:'position:absolute;left:-9999px;top:auto;width:1px;height:1px;overflow:hidden'});
          var trapInput=el('input',{type:'text',name:'company',tabindex:'-1',autocomplete:'off','aria-label':'Leave this empty'});trap.appendChild(trapInput);form.appendChild(trap);
          def.fields.forEach(function(f){
            var id='kv-'+def.id.slice(0,8)+'-'+(uid++),row=el('div',{'class':'kv-field',style:'margin:0 0 12px'});
            row.appendChild(el('label',{'for':id,style:'display:block;margin:0 0 4px'},f.label+(f.required?'':' (optional)')));
            var input;
            if(f.input==='textarea'){input=el('textarea',{rows:'4',maxlength:'2000'});}
            else if(f.input==='select'){input=el('select');input.appendChild(el('option',{value:''},'Choose'));(f.options||[]).forEach(function(o){input.appendChild(el('option',{value:o},o));});}
            else{input=el('input',{type:f.input,maxlength:'200'});if(f.input==='number'){input.setAttribute('min','1');input.setAttribute('max','500');}}
            input.id=id;input.name=f.key;input.style.cssText='width:100%;box-sizing:border-box;padding:8px';if(f.required)input.setAttribute('required','required');
            ids[f.key]=input;row.appendChild(input);form.appendChild(row);
          });
          var boxes={};
          [['email',def.consent.email],['sms',def.consent.sms]].forEach(function(c){
            if(!c[1])return;var id='kv-'+def.id.slice(0,8)+'-'+(uid++),row=el('div',{'class':'kv-consent',style:'margin:0 0 12px'});
            var box=el('input',{type:'checkbox',id:id});boxes[c[0]]=box;row.appendChild(box);
            row.appendChild(el('label',{'for':id,style:'margin-left:6px'},c[1]));form.appendChild(row);
          });
          var status=el('p',{role:'status','aria-live':'polite',style:'margin:8px 0'});
          var captcha=null;
          if(def.captcha){
            captcha={token:null,widget:null,box:el('div',{'class':'kv-captcha',style:'margin:0 0 12px'})};form.appendChild(captcha.box);
            turnstile().then(function(t){captcha.widget=t.render(captcha.box,{sitekey:def.captcha.siteKey,action:'form',
              callback:function(v){captcha.token=v;},'expired-callback':function(){captcha.token=null;},'error-callback':function(){captcha.token=null;}});})
              .catch(function(){status.textContent='The robot check could not load. Please refresh the page.';});
          }
          function resetCaptcha(){if(captcha){captcha.token=null;if(window.turnstile&&captcha.widget!==null)window.turnstile.reset(captcha.widget);}}
          var button=el('button',{type:'submit'},def.button);
          form.appendChild(button);form.appendChild(status);
          form.addEventListener('submit',function(ev){
            ev.preventDefault();status.textContent='';
            var body={company:trapInput.value,elapsedMs:Date.now()-opened,landingPage:location.href,referrer:document.referrer||null};
            var u=utms();body.utmSource=u.utm_source;body.utmMedium=u.utm_medium;body.utmCampaign=u.utm_campaign;body.utmTerm=u.utm_term;body.utmContent=u.utm_content;
            for(var k in ids){body[k]=ids[k].value;}
            for(var m=0;m<def.fields.length;m++){var f=def.fields[m];if(f.required&&!String(ids[f.key].value).trim()){status.textContent='Enter '+f.label.toLowerCase()+'.';ids[f.key].focus();return;}}
            body.emailConsent=!!(boxes.email&&boxes.email.checked);body.smsConsent=!!(boxes.sms&&boxes.sms.checked);
            if(captcha){if(!captcha.token){status.textContent='Please complete the check that you are not a robot.';return;}body.captchaToken=captcha.token;}
            button.disabled=true;
            api('/api/public/forms/'+def.id+'/submit',{method:'POST',body:JSON.stringify(body)}).then(function(r){return r.json().catch(function(){return {};}).then(function(j){return {ok:r.ok,j:j};});}).then(function(x){
              if(!x.ok){status.textContent=x.j.title||'Something went wrong. Please try again.';resetCaptcha();button.disabled=false;return;}
              if(x.j.redirectUrl){location.href=x.j.redirectUrl;return;}
              host.textContent='';host.appendChild(el('p',{role:'status'},x.j.message||'Thanks.'));
            }).catch(function(){status.textContent='We could not send that. Please try again.';resetCaptcha();button.disabled=false;});
          });
          host.appendChild(form);
        }
        function start(){
          var hosts=document.querySelectorAll('[data-kavanii-form]');
          Array.prototype.forEach.call(hosts,function(h){
            var id=h.getAttribute('data-kavanii-form');if(!/^[0-9a-fA-F-]{36}$/.test(id))return;
            api('/api/public/forms/'+id).then(function(r){if(!r.ok)throw 0;return r.json();}).then(function(def){render(h,def);}).catch(function(){});
          });
        }
        if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start);else start();
        })();
        """;

    public static string EmbedSnippet(string baseUrl, Guid id) =>
        $"<div data-kavanii-form=\"{id}\"></div>\n<script src=\"{baseUrl}{PublicPath}/embed.js\" defer></script>\n" +
        $"<noscript><a href=\"{baseUrl}{PublicPath}/{id}/page\">Open the form</a></noscript>";

    /// <summary>The same form on a page of its own, for sites that can't run the script.</summary>
    public static string HostedPage(LeadForm f) =>
        "<!doctype html><html lang=\"en-AU\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
        $"<title>{WebUtility.HtmlEncode(f.Name)}</title></head><body style=\"font-family:Arial,Helvetica,sans-serif;max-width:480px;margin:32px auto;padding:0 16px\">" +
        $"<h1 style=\"font-size:22px\">{WebUtility.HtmlEncode(f.Name)}</h1><div data-kavanii-form=\"{f.Id}\"></div>" +
        $"<script src=\"{PublicPath}/embed.js\" defer></script></body></html>";
}

// ---------- Endpoints ----------

public static partial class MarketingEndpoints
{
    private static void MapFormEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        // Public: anonymous, rate limited, and callable from the website's origins only (Web:ChatOrigins).
        var pub = app.MapGroup(LeadForms.PublicPath).AllowAnonymous().WithTags("Marketing: public forms");
        pub.MapGet("/embed.js", EmbedScriptFile).RequireRateLimiting(EngageSetup.PublicPolicy);
        pub.MapGet("/{id:guid}", PublicFormDefinition).RequireRateLimiting(EngageSetup.PublicPolicy).RequireCors("public-chat");
        pub.MapGet("/{id:guid}/page", PublicFormPage).RequireRateLimiting(EngageSetup.PublicPolicy);
        pub.MapPost("/{id:guid}/submit", PublicFormSubmitAsync).DisableAntiforgery()
            .RequireRateLimiting(EngageSetup.PublicPolicy).RequireCors("public-chat");

        view.MapGet("/forms", ListForms);
        view.MapGet("/forms/{id:guid}", GetForm);
        view.MapGet("/forms/{id:guid}/submissions", FormSubmissions);
        manage.MapPost("/forms", CreateForm);
        manage.MapPut("/forms/{id:guid}", UpdateForm);
    }

    private static object FormDto(LeadForm f, int submissions, DateTime? last, string? campaignName) => new
    {
        f.Id, f.Name, f.Type, typeLabel = LeadFormTypes.Label(f.Type), f.Active, fields = LeadForms.ReadFields(f.Fields),
        f.ConsentEmailText, f.ConsentSmsText, f.ThanksMessage, f.RedirectUrl, f.Tag, f.CampaignId, campaignName, f.Captcha, submissions,
        lastSubmissionUtc = last, f.CreatedBy, f.CreatedUtc, f.UpdatedUtc,
    };

    private static async Task<IResult> ListForms(BackOfficeDbContext db, ClaimsPrincipal user, IConfiguration config, CancellationToken ct)
    {
        var forms = await db.Set<LeadForm>().AsNoTracking().OrderByDescending(f => f.CreatedUtc).ToListAsync(ct);
        var counts = (await db.Set<LeadFormSubmission>().AsNoTracking().GroupBy(s => s.FormId)
            .Select(g => new { Id = g.Key, Count = g.Count(), Last = g.Max(s => s.SubmittedUtc) }).ToListAsync(ct))
            .ToDictionary(x => x.Id);
        var programs = await db.Set<MarketingProgram>().AsNoTracking().Select(p => new { p.Id, p.Name }).ToListAsync(ct);
        return Results.Ok(new
        {
            items = forms.Select(f => FormDto(f, counts.GetValueOrDefault(f.Id)?.Count ?? 0, counts.GetValueOrDefault(f.Id)?.Last,
                programs.FirstOrDefault(p => p.Id == f.CampaignId)?.Name)),
            types = LeadFormTypes.All.Select(t => new { key = t, label = LeadFormTypes.Label(t) }),
            fields = LeadFormFields.All.Select(k => new { key = k, label = LeadFormFields.Label(k) }),
            canManage = CanManage(user),
            captchaReady = CaptchaSettings.From(config).Configured,
        });
    }

    private static string PublicBase(MarketingSettings marketing, HttpRequest request) =>
        (marketing.PublicBaseUrl ?? $"{request.Scheme}://{request.Host}").TrimEnd('/');

    private static async Task<IResult> GetForm(Guid id, BackOfficeDbContext db, MarketingSettings marketing, HttpRequest request,
        CancellationToken ct)
    {
        var f = await db.Set<LeadForm>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound("form");
        var count = await db.Set<LeadFormSubmission>().CountAsync(s => s.FormId == id, ct);
        var last = await db.Set<LeadFormSubmission>().Where(s => s.FormId == id).MaxAsync(s => (DateTime?)s.SubmittedUtc, ct);
        var campaign = f.CampaignId is { } c ? await db.Set<MarketingProgram>().Where(p => p.Id == c).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        var b = PublicBase(marketing, request);
        return Results.Ok(new
        {
            form = FormDto(f, count, last, campaign), embed = LeadForms.EmbedSnippet(b, f.Id),
            pageUrl = $"{b}{LeadForms.PublicPath}/{f.Id}/page",
        });
    }

    private static async Task<IResult> FormSubmissions(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.Set<LeadForm>().AnyAsync(f => f.Id == id, ct)) return NotFound("form");
        var rows = await (from s in db.Set<LeadFormSubmission>().AsNoTracking().Where(s => s.FormId == id)
                          join l in db.Set<Lead>().AsNoTracking() on s.LeadId equals l.Id into ls
                          from l in ls.DefaultIfEmpty()
                          orderby s.SubmittedUtc descending
                          select new
                          {
                              s.Id, s.SubmittedUtc, s.LeadId, s.PageUrl, s.EmailConsent, s.SmsConsent,
                              practiceName = l == null ? null : l.PracticeName, contactName = l == null ? null : l.ContactName,
                              contactEmail = l == null ? null : l.ContactEmail,
                          }).Take(200).ToListAsync(ct);
        var total = await db.Set<LeadFormSubmission>().CountAsync(s => s.FormId == id, ct);
        return Results.Ok(new { items = rows, total });
    }

    private static async Task<(string? Error, List<LeadFormField> Fields)> ApplyFormAsync(LeadForm f, LeadFormRequest r, BackOfficeDbContext db,
        IConfiguration config, CancellationToken ct)
    {
        if (LeadForms.Validate(r, out var fields) is { } error) return (error, fields);
        var captcha = r.Captcha ?? f.Captcha;
        // Turning it on needs the keys; a form already asking keeps the setting if they're later removed.
        if (captcha && !f.Captcha && !CaptchaSettings.From(config).Configured)
            return ("Captcha isn't set up yet. Add the Cloudflare Turnstile keys in Admin → Settings → Captcha first.", fields);
        if (r.CampaignId is { } c && !await db.Set<MarketingProgram>().AnyAsync(p => p.Id == c, ct)) return ("That campaign wasn't found.", fields);
        f.Name = Clean(r.Name, 100)!;
        f.Type = r.Type!;
        f.Active = r.Active ?? f.Active;
        f.Fields = JsonSerializer.Serialize(fields, LeadForms.Json);
        f.ConsentEmailText = Clean(r.ConsentEmailText, 300);
        f.ConsentSmsText = Clean(r.ConsentSmsText, 300);
        f.ThanksMessage = Clean(r.ThanksMessage, 300) ?? LeadForms.DefaultThanks;
        f.RedirectUrl = Clean(r.RedirectUrl, 500);
        f.Tag = Clean(r.Tag, 60) is { } t ? EngageRules.Tag(t) : null;
        f.CampaignId = r.CampaignId;
        f.Captcha = captcha;
        return (null, fields);
    }

    private static async Task<IResult> CreateForm(LeadFormRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the form's details.");
        var now = Now(clock);
        var f = new LeadForm { CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now };
        if ((await ApplyFormAsync(f, r, db, config, ct)).Error is { } error) return Bad(error);
        db.Set<LeadForm>().Add(f);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, LeadForms.AuditAction, $"form {f.Id}", AuditStatus.Success, $"create {f.Type}");
        return Results.Ok(FormDto(f, 0, null, null));
    }

    private static async Task<IResult> UpdateForm(Guid id, LeadFormRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var f = await db.Set<LeadForm>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound("form");
        if (r is null) return Bad("Enter the form's details.");
        if ((await ApplyFormAsync(f, r, db, config, ct)).Error is { } error) return Bad(error);
        f.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, LeadForms.AuditAction, $"form {f.Id}", AuditStatus.Success,
            f.Active ? "update" : "update; switched off");
        return Results.Ok(FormDto(f, await db.Set<LeadFormSubmission>().CountAsync(s => s.FormId == id, ct), null, null));
    }

    // ---------- Public ----------

    private static IResult EmbedScriptFile(HttpContext http)
    {
        http.Response.Headers.CacheControl = "public, max-age=300";
        return Results.Text(LeadForms.EmbedScript, "application/javascript");
    }

    private static async Task<IResult> PublicFormDefinition(Guid id, BackOfficeDbContext db, IConfiguration config, CancellationToken ct)
    {
        var f = await db.Set<LeadForm>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Active, ct);
        if (f is null) return NotFound("form");
        var keys = CaptchaSettings.From(config);
        return Results.Ok(new
        {
            id = f.Id, name = f.Name, type = f.Type, button = LeadFormTypes.Button(f.Type),
            fields = LeadForms.ReadFields(f.Fields).Select(x => new
            {
                key = x.Key, label = LeadFormFields.Label(x.Key), required = x.Required, input = LeadFormFields.InputType(x.Key),
                options = x.Key == LeadFormFields.State ? LeadFormFields.States : null,
            }),
            consent = new { email = f.ConsentEmailText, sms = f.ConsentSmsText },
            // Only the public site key; the secret stays here.
            captcha = f.Captcha && keys.Configured ? new { provider = CaptchaSettings.Provider, siteKey = keys.SiteKey } : null,
        });
    }

    private static async Task<IResult> PublicFormPage(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var f = await db.Set<LeadForm>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Active, ct);
        return f is null ? NotFound("form") : Results.Content(LeadForms.HostedPage(f), "text/html");
    }

    /// <summary>
    /// The same protections as the website lead form: rate limit, hidden field and minimum fill time (bots get the same
    /// thank-you and nothing is saved), duplicate merge, customers skipped quietly, UTM capture. Consent is recorded
    /// only when the person ticks the box, with the form and the words they agreed to.
    /// </summary>
    private static async Task<IResult> PublicFormSubmitAsync(Guid id, PublicFormSubmit? r, BackOfficeDbContext db, AuditLog audit,
        IConfiguration config, ICaptchaVerifier captcha, TimeProvider clock, ILoggerFactory logs, CancellationToken ct)
    {
        var form = await db.Set<LeadForm>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Active, ct);
        if (form is null) return NotFound("form");
        if (r is null) return Bad("Enter your details.");
        var thanks = Results.Ok(new { ok = true, message = form.ThanksMessage, redirectUrl = form.RedirectUrl });
        if (!string.IsNullOrWhiteSpace(r.Company) || r.ElapsedMs is null or < AttributionRules.MinFillMs)
        {
            logs.CreateLogger("Kavanii.PublicLeads").LogInformation("A website form was ignored as likely spam.");
            return thanks;
        }

        // Only the questions this form asks are read.
        var fields = LeadForms.ReadFields(form.Fields);
        string? Value(string key, string? raw, int max) => fields.Any(f => f.Key == key) ? Clean(raw, max) : null;
        var name = Value(LeadFormFields.Name, r.Name, 200);
        var email = Value(LeadFormFields.Email, r.Email, 254);
        var phone = Value(LeadFormFields.Phone, r.Phone, 40);
        var practice = Value(LeadFormFields.Practice, r.Practice, 300);
        var profession = Value(LeadFormFields.Profession, r.Profession, 60);
        var practitioners = Value(LeadFormFields.Practitioners, r.Practitioners, 10);
        var state = Value(LeadFormFields.State, r.State, 10)?.ToUpperInvariant();
        var message = Value(LeadFormFields.Message, r.Message, 2000);
        foreach (var f in fields.Where(f => f.Required))
        {
            var present = f.Key switch
            {
                LeadFormFields.Name => name, LeadFormFields.Email => email, LeadFormFields.Phone => phone,
                LeadFormFields.Practice => practice, LeadFormFields.Profession => profession,
                LeadFormFields.Practitioners => practitioners, LeadFormFields.State => state, _ => message,
            };
            if (present is null) return Bad($"Enter {LeadFormFields.Label(f.Key).ToLowerInvariant()}.");
        }
        if (email is not null && EngageRules.Email(email) is null) return Bad("That email address doesn't look right.");
        if (email is null && phone is null) return Bad("Enter an email address or phone number so we can reply.");
        if (state is not null && !LeadFormFields.States.Contains(state)) return Bad("Choose a state from the list.");
        int? count = null;
        if (practitioners is not null)
        {
            if (!int.TryParse(practitioners, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 500)
                return Bad("Enter the number of practitioners as a whole number, 1 to 500.");
            count = n;
        }

        var now = Now(clock);
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Website, PractitionerCount = count };
        var basics = new LeadRequest(LeadSources.Website, practice ?? $"Website enquiry: {name ?? email ?? phone}", name, email, phone,
            null, profession, null, state, null, null, message);
        if (ApplyLead(lead, basics) is { } error) return Bad(error);

        var wantsEmail = r.EmailConsent == true && form.ConsentEmailText is { Length: > 0 } && lead.ContactEmail is not null;
        var wantsSms = r.SmsConsent == true && form.ConsentSmsText is { Length: > 0 } && EngageRules.Mobile(phone) is not null;
        if (wantsEmail)
        {
            lead.EmailConsent = true;
            lead.EmailConsentUtc = now;
            lead.EmailConsentSource = LeadForms.ConsentSource(form, form.ConsentEmailText);
        }
        if (wantsSms)
        {
            lead.SmsConsent = true;
            lead.SmsConsentUtc = now;
            lead.SmsConsentSource = LeadForms.ConsentSource(form, form.ConsentSmsText);
        }

        // Checked last, after the answers are valid: a token can only be checked once.
        if (form.Captcha && CaptchaSettings.From(config) is { Configured: true } keys)
        {
            switch (await captcha.VerifyAsync(keys.SecretKey!, r.CaptchaToken, ct))
            {
                case CaptchaResult.Failed:
                    return Bad("Please complete the check that you're not a robot, then send the form again.");
                case CaptchaResult.Unavailable:
                    // Cloudflare down or a bad secret: don't lose real enquiries. The hidden field and fill time still apply.
                    logs.CreateLogger("Kavanii.PublicLeads").LogWarning("The captcha couldn't be checked for a website form; it was accepted.");
                    break;
            }
        }

        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail) is not null) return thanks;

        var (saved, _) = await SaveOrMergeLeadAsync(db, lead, WebsiteForm, $"the form \"{form.Name}\"", audit, now, ct);
        if (wantsEmail && !saved.EmailConsent)
        {
            saved.EmailConsent = true; saved.EmailConsentUtc = now; saved.EmailConsentSource = lead.EmailConsentSource;
        }
        if (wantsSms && !saved.SmsConsent)
        {
            saved.SmsConsent = true; saved.SmsConsentUtc = now; saved.SmsConsentSource = lead.SmsConsentSource;
        }
        var touch = new LeadTouchRequest(r.LandingPage, r.Referrer, r.UtmSource, r.UtmMedium, r.UtmCampaign, r.UtmTerm,
            r.UtmContent, $"Form: {form.Name}");
        RecordTouch(db, saved, touch, $"Form: {form.Name}", now);
        RecordSignal(db, saved, form.Type == LeadFormTypes.Demo ? IntentSignals.DemoRequest : IntentSignals.WebsiteForm,
            $"{form.Name}", $"Form: {form.Name}", now);
        if (saved.CampaignId is null && AttributionRules.CampaignPrefix(r.UtmCampaign) is { } prefix)
        {
            var ids = await db.Set<MarketingProgram>().AsNoTracking().Select(p => p.Id).ToListAsync(ct);
            saved.CampaignId = ids.FirstOrDefault(pid => pid.ToString("N").StartsWith(prefix, StringComparison.Ordinal)) is { } pid && pid != Guid.Empty ? pid : null;
        }
        if (saved.CampaignId is null && form.CampaignId is { } fc && await db.Set<MarketingProgram>().AnyAsync(p => p.Id == fc, ct))
            saved.CampaignId = fc;

        // A tag only goes on someone who agreed to email: that's what enrols them in the tag's sequences.
        if (wantsEmail && form.Tag is { Length: > 0 } tag &&
            await EngageAudience.EnsureFromLeadAsync(db, saved, $"Form: {form.Name}", now, ct) is { } subscriber)
        {
            subscriber.Tags = EngageRules.StoreTags(EngageRules.ReadTags(subscriber.Tags).Append(tag).Distinct().Take(30));
            subscriber.UpdatedUtc = now;
        }
        db.Set<LeadFormSubmission>().Add(new LeadFormSubmission
        {
            FormId = form.Id, LeadId = saved.Id, PageUrl = Clean(r.LandingPage, 500), EmailConsent = wantsEmail, SmsConsent = wantsSms,
            SubmittedUtc = now,
        });
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        return thanks;
    }
}
