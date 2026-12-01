import json, os, sys, uuid
from jsonschema import Draft202012Validator as V
from referencing import Registry, Resource
# DEC-614: read schemas from this repo's contract/ (next to this script), not a hard-coded path.
d = os.path.dirname(os.path.abspath(__file__)) + "/"
print("check_schemas contract dir:", d)
s = {n: json.load(open(d+n)) for n in ["openid-configuration.schema.json","claims.schema.json","audit-events.schema.json","device-attestation.schema.json","standin-ui.schema.json"]}
for n,x in s.items(): V.check_schema(x); print("schema ok", n)
fc = V.FORMAT_CHECKER
def val(schema, inst, ref=None):
    sch = {"$ref": ref} if ref else schema
    if ref: sch = dict(schema, **{"$ref": ref}); sch.pop("description",None)
    return sorted(e.message[:90] for e in V(sch, format_checker=fc).iter_errors(inst))
disc = {"issuer":"http://localhost:5080/standin","authorization_endpoint":"http://localhost:5080/standin/connect/authorize","token_endpoint":"http://localhost:8084/standin/connect/token","revocation_endpoint":"http://localhost:8084/standin/connect/revoke","end_session_endpoint":"http://localhost:5080/standin/connect/endsession","jwks_uri":"http://localhost:5080/standin/.well-known/jwks","response_types_supported":["code"],"grant_types_supported":["authorization_code","refresh_token"],"code_challenge_methods_supported":["S256"],"token_endpoint_auth_methods_supported":["client_secret_basic","private_key_jwt"],"id_token_signing_alg_values_supported":["RS256"],"subject_types_supported":["public"],"token_endpoint_auth_signing_alg_values_supported":["RS256"],"revocation_endpoint_auth_methods_supported":["client_secret_basic","private_key_jwt"],"authorization_response_iss_parameter_supported":True}
print("disc good", val(s["openid-configuration.schema.json"], disc))
print("disc +userinfo (expect err)", val(s["openid-configuration.schema.json"], dict(disc, userinfo_endpoint="x")))
print("disc plain (expect err)", val(s["openid-configuration.schema.json"], dict(disc, code_challenge_methods_supported=["plain","S256"])))
u=lambda: str(uuid.uuid4())
base={"session_kind":"normal","iss":"http://localhost:5080/standin","sub":u(),"aud":"cash-advance-api","exp":1300,"iat":1000,"jti":"j"*20,"scope":"cash_advance_api","client_id":"cash_advance_bff","login_provider":"database","amr":["pwd","otp","mfa"],"auth_time":990,"x_standin":True}
c=s["claims.schema.json"]
cachd=dict(base,perm_version=3,partner_id=u(),cachd_client_id=u(),location_id=u())
print("cachd good", val(c,cachd,"#/$defs/access_token_cachd"))
print("cachd no perm_version (expect err)", val(c,{k:v for k,v in cachd.items() if k!="perm_version"},"#/$defs/access_token_cachd"))
print("cachd + roles (expect err)", val(c,dict(cachd,roles=["x"]),"#/$defs/access_token_cachd"))
print("other good", val(c,base,"#/$defs/access_token_other"))
print("other + perm_version (expect err)", val(c,dict(base,perm_version=1),"#/$defs/access_token_other"))
print("other + org (expect err)", val(c,dict(base,partner_id=u(),location_id=u()),"#/$defs/access_token_other"))
print("other org on good", val(c,dict(base,partner_id=u(),location_id=u()),"#/$defs/access_token_other_org_claims"))
print("other org on + perm_version (expect err)", val(c,dict(base,partner_id=u(),location_id=u(),perm_version=1),"#/$defs/access_token_other_org_claims"))
idt={"session_kind":"normal","iss":"i","sub":u(),"aud":"cash_advance_bff","azp":"cash_advance_bff","exp":2,"iat":1,"nonce":"n","auth_time":1,"amr":["pwd","otp","mfa"]}
print("id good", val(c,idt,"#/$defs/id_token_code"))
print("id + sid (expect err)", val(c,dict(idt,sid="s"),"#/$defs/id_token_code"))
a=s["audit-events.schema.json"]
env=lambda t,o,det,**kw: dict({"event_id":u(),"schema":"cachd.log","schema_version":"1.0.0","category":"event","event_type":t,"occurred_at":"2026-11-02T19:40:00Z","outcome":o,"is_audit":True,"actor":{"user_id":u(),"session_id":"ls1"},"source":{"service":"login-standin"},"details":det,"session_kind":"normal","scope":{"partner_id":u(),"location_ids":[u()]}},**kw)
print("denied attestation_invalid", val(a,env("auth.app_access.denied","denied",{"reason":"attestation_invalid"},target={"type":"app","id":"cash_advance"})))
print("denied bogus reason (expect err)", bool(val(a,env("auth.app_access.denied","denied",{"reason":"tenant_mismatch"},target={"type":"app","id":"cash_advance"}))))
print("signed_in hub_handoff", val(a,env("auth.app.signed_in","success",{"method":"hub_handoff","auth_time":990,"amr":["mfa"]},target={"type":"app","id":"cash_advance"},action="login")))
print("login.failed remote_session", val(a,env("auth.login.failed","failure",{"username_hmac":"a"*64,"reason":"remote_session","provider_kind":"database"},actor={"user_id":None})))
print("login.failed with password (expect err)", bool(val(a,env("auth.login.failed","failure",{"username_hmac":"a"*64,"reason":"locked","provider_kind":"database","password":"x"},actor={"user_id":None}))))
print("reuse_detected", val(a,env("auth.refresh.reuse_detected","failure",{})))
print("unknown event (expect err)", bool(val(a,env("auth.foo.bar","success",{}))))
print("denied notfromhub", val(a,env("auth.app_access.denied","denied",{"reason":"notfromhub"},target={"type":"app","id":"cash_advance"})))
print("envelope cachd_client_id", val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},scope={"cachd_client_id":u(),"partner_id":u()})))
print("envelope cachd_client_id not uuid (expect err)", bool(val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},scope={"cachd_client_id":"x"}))))
print("reset_requested", val(a,env("auth.password.reset_requested","success",{"channel":"email"})))
# v1.1 (S2a, DEC-096): approval_id removed, details closed; full positive/negative cases in contract/check_v1_1_s2a.py
print("provider.changed v1 shape with approval_id (v1.1: expect err)", bool(val(a,env("auth.provider.changed","success",{"location_id":u(),"before":{"kind":"database"},"after":{"kind":"entra"},"approval_id":"ap1"}))))
for t in ["auth.identity.linked","auth.identity.unlinked","auth.bootstrap.completed","auth.mfa.policy_exclusion_detected"]:  # v1.1: change_requested removed (DEC-096)
    print("not-emitted", t, val(a,env(t,"success",{})))
print("iam other (expect err)", bool(val(a,env("iam.role.assigned","success",{}))))
at=s["device-attestation.schema.json"]
good={"header":{"alg":"ES256","kid":"standin-pc-01","typ":"cachd-attestation+jwt"},"claims":{"nonce":"n"*22,"device_id":"standin-pc-01","remote_session":False,"iat":1000,"exp":1060,"aud":"http://localhost:5080/standin","purpose":"signin"}}
print("attest good", val(at,good))
print("attest HS256 (expect err)", bool(val(at,dict(good,header=dict(good["header"],alg="HS256")))))
print("attest jwk embedded (expect err)", bool(val(at,dict(good,header=dict(good["header"],jwk={})))))
print("attest no nonce (expect err)", bool(val(at,dict(good,claims={k:v for k,v in good["claims"].items() if k!="nonce"}))))
print("attest extra claim (expect err)", bool(val(at,dict(good,claims=dict(good["claims"],jti="x")))))
print("attest remote_session true (schema-valid)", val(at,dict(good,claims=dict(good["claims"],remote_session=True))))

O=s["openid-configuration.schema.json"]
print("disc stand-in exact keys", val(O,disc,"#/$defs/standin_exact_keys"))
print("disc stand-in extra key (expect err)", bool(val(O,dict(disc,foo=1),"#/$defs/standin_exact_keys")))
print("disc iss_parameter false (expect err)", bool(val(O,dict(disc,authorization_response_iss_parameter_supported=False))))
print("disc missing iss_parameter (expect err)", bool(val(O,{k:v for k,v in disc.items() if k!="authorization_response_iss_parameter_supported"})))
print("disc scopes_supported (expect err)", bool(val(O,dict(disc,scopes_supported=["openid"]))))
print("access aud array (expect err)", bool(val(c,dict(cachd,aud=["cash-advance-api"]),"#/$defs/access_token_cachd")))
print("access aud unknown (expect err)", bool(val(c,dict(cachd,aud="other-api"),"#/$defs/access_token_cachd")))
print("amr wiaormfa (expect err)", bool(val(c,dict(cachd,amr=["wiaormfa"]),"#/$defs/access_token_cachd")))
print("login.succeeded attestation=invalid", val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"],"attestation":"invalid"})))
print("login.succeeded attestation=bogus (expect err)", bool(val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"],"attestation":"trusted"}))))
print("session.revoked user_disabled", val(a,env("auth.session.revoked","success",{"reason":"user_disabled"})))
print("iam.permission.other (expect err)", bool(val(a,env("iam.permission.granted","success",{}))))
for pu,au in [("handoff","http://localhost:5080/standin"),("cage_action","cash-advance-server")]:
    print("attest purpose",pu, val(at,dict(good,claims=dict(good["claims"],purpose=pu,aud=au))))
print("attest wrong purpose (expect err)", bool(val(at,dict(good,claims=dict(good["claims"],purpose="login")))))
print("attest aud array (expect err)", bool(val(at,dict(good,claims=dict(good["claims"],aud=["x"])))))
print("attest no aud (expect err)", bool(val(at,dict(good,claims={k:v for k,v in good["claims"].items() if k!="aud"}))))
print("attest no purpose (expect err)", bool(val(at,dict(good,claims={k:v for k,v in good["claims"].items() if k!="purpose"}))))
print("attest empty aud (expect err)", bool(val(at,dict(good,claims=dict(good["claims"],aud="")))))
for alg in ["RS256","ES384","none","PS256"]:
    print("attest alg",alg,"(expect err)", bool(val(at,dict(good,header=dict(good["header"],alg=alg)))))
print("attest crit (expect err)", bool(val(at,dict(good,header=dict(good["header"],crit=["exp"])))))
print("attest no typ (expect err)", bool(val(at,dict(good,header={k:v for k,v in good["header"].items() if k!="typ"}))))
print("NOTE: wrong-aud-for-purpose (e.g. cage_action with login issuer) is a server check (6.7), not schema-expressible without deployment URLs")

# ---- v1-d4 additions [TL Decision 2026-11-02, CR-01/CR-03/CR-21, OQ-15/22/37/38] ----
FAIL=[]
def exp(name, errs, want_err):
    ok = bool(errs)==want_err; print(("PASS " if ok else "FAIL ")+name, errs if not want_err else bool(errs))
    if not ok: FAIL.append(name)
noform=lambda schema,inst,ref: sorted(e.message[:90] for e in V(dict(schema,**{"$ref":ref})).iter_errors(inst))
exp("id_token_code good", val(c,idt,"#/$defs/id_token_code"), False)
exp("id_token_code missing nonce", val(c,{k:v for k,v in idt.items() if k!="nonce"},"#/$defs/id_token_code"), True)
exp("id_token_refresh good (no nonce)", val(c,{k:v for k,v in idt.items() if k!="nonce"},"#/$defs/id_token_refresh"), False)
exp("id_token_refresh with nonce", val(c,idt,"#/$defs/id_token_refresh"), True)
exp("id_token_refresh + sid", val(c,dict({k:v for k,v in idt.items() if k!="nonce"},sid="s"),"#/$defs/id_token_refresh"), True)
exp("old id_token def gone", ["missing"] if "id_token" in c["$defs"] else [], False)
exp("sub not uuid (format on)", val(c,dict(idt,sub="user-1"),"#/$defs/id_token_code"), True)
exp("sub not uuid (format OFF, pattern catches)", noform(c,dict(idt,sub="user-1"),"#/$defs/id_token_code"), True)
exp("sub uuid upper-case ok (format OFF)", noform(c,dict(idt,sub=u().upper()),"#/$defs/id_token_code"), False)
exp("cachd partner_id not uuid (format OFF)", noform(c,dict(cachd,partner_id="p1"),"#/$defs/access_token_cachd"), True)
exp("amr raw ngcmfa (must be mapped to mfa, CR-02)", val(c,dict(cachd,amr=["pwd","ngcmfa"]),"#/$defs/access_token_cachd"), True)
exp("amr recovery-code [pwd] ok", val(c,dict(cachd,amr=["pwd"]),"#/$defs/access_token_cachd"), False)
exp("amr wiaormfa err", val(c,dict(cachd,amr=["pwd","wiaormfa"]),"#/$defs/access_token_cachd"), True)
adm=dict(base,aud="backoffice-api",scope="backoffice_api",client_id="backoffice_bff",partner_id=u(),admin_type="partner")
exp("admin token good (no location_id)", val(c,adm,"#/$defs/access_token_admin"), False)
exp("admin token with location_id", val(c,dict(adm,location_id=u()),"#/$defs/access_token_admin"), True)
exp("admin token aud cash-advance-api", val(c,dict(adm,aud="cash-advance-api"),"#/$defs/access_token_admin"), True)
exp("cachd token without location_id", val(c,{k:v for k,v in cachd.items() if k!="location_id"},"#/$defs/access_token_cachd"), True)
exp("attest header extra key (kid2)", val(at,dict(good,header=dict(good["header"],kid2="x"))), True)
exp("attest header extra key (x5t)", val(at,dict(good,header=dict(good["header"],x5t="x"))), True)
exp("attest header exact keys", val(at,good), False)
exp("attest no typ", val(at,dict(good,header={k:v for k,v in good["header"].items() if k!="typ"})), True)
exp("attest no aud", val(at,dict(good,claims={k:v for k,v in good["claims"].items() if k!="aud"})), True)
exp("attest device_id 128 chars ok", val(at,dict(good,header=dict(good["header"],kid="d"*128),claims=dict(good["claims"],device_id="d"*128))), False)
exp("attest device_id 129 chars", val(at,dict(good,claims=dict(good["claims"],device_id="d"*129))), True)
exp("audit auth.provider.change_requested (v1.1: removed, DEC-096 / LD §17 item 15)", val(a,env("auth.provider.change_requested","success",{})), True)
exp("v1.1 provider.changed v1 shape with approval_id now rejected", val(a,env("auth.provider.changed","success",{"location_id":u(),"before":{"kind":"database"},"after":{"kind":"entra"},"approval_id":"ap1"})), True)
exp("v1.1 provider.changed empty before/after rejected", val(a,env("auth.provider.changed","success",{"location_id":u(),"before":{},"after":{}})), True)
exp("audit old iam.permission.change_requested", val(a,env("iam.permission.change_requested","success",{})), True)
exp("audit scope with location_ids", val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},scope={"partner_id":u(),"cachd_client_id":u(),"location_ids":[u()]})), False)
exp("audit scope.client_id (old name)", val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},scope={"client_id":u()})), True)
exp("audit event_id not uuid (format OFF)", sorted(e.message for e in V(a).iter_errors(dict(env("auth.refresh.reuse_detected","failure",{}),event_id="e1"))), True)
# [TL Decision 2026-11-02 8:26 PM] accepted proposals, admin super/partner, location mapping
su=s["standin-ui.schema.json"]
# [TL Decision 2026-11-02 8:29 PM] admin_type discriminator
nop={k:v for k,v in adm.items() if k!="partner_id"}
sup=dict(nop,admin_type="super")
exp("super admin (no partner_id) ok", val(c,sup,"#/$defs/access_token_admin"), False)
exp("partner admin with partner_id ok", val(c,adm,"#/$defs/access_token_admin"), False)
exp("partner admin without partner_id", val(c,nop,"#/$defs/access_token_admin"), True)
exp("super admin with partner_id", val(c,dict(sup,partner_id=u()),"#/$defs/access_token_admin"), True)
exp("admin_type missing", val(c,{k:v for k,v in adm.items() if k!="admin_type"},"#/$defs/access_token_admin"), True)
exp("admin_type other value", val(c,dict(sup,admin_type="location"),"#/$defs/access_token_admin"), True)
exp("super admin with location_id", val(c,dict(sup,location_id=u()),"#/$defs/access_token_admin"), True)
# v1.1 8.16 [Owner decision 2026-11-30]: optional preferred_username on /admin access tokens (display only)
exp("v1.1 8.16 super admin with preferred_username ok", val(c,dict(sup,preferred_username="local_sa"),"#/$defs/access_token_admin"), False)
exp("v1.1 8.16 partner admin with preferred_username ok", val(c,dict(adm,preferred_username="pat@example.com"),"#/$defs/access_token_admin"), False)
exp("v1.1 8.16 preferred_username 256 chars ok", val(c,dict(sup,preferred_username="a"*256),"#/$defs/access_token_admin"), False)
exp("v1.1 8.16 preferred_username empty", val(c,dict(sup,preferred_username=""),"#/$defs/access_token_admin"), True)
exp("v1.1 8.16 preferred_username null", val(c,dict(sup,preferred_username=None),"#/$defs/access_token_admin"), True)
exp("v1.1 8.16 preferred_username 257 chars", val(c,dict(sup,preferred_username="a"*257),"#/$defs/access_token_admin"), True)
exp("v1.1 8.16 preferred_username not a string", val(c,dict(sup,preferred_username=7),"#/$defs/access_token_admin"), True)
exp("v1.1 8.16 preferred_username with a control character", val(c,dict(sup,preferred_username="a\nb"),"#/$defs/access_token_admin"), True)
exp("v1.1 8.16 a name claim other than preferred_username still rejected", val(c,dict(sup,name="Pat"),"#/$defs/access_token_admin"), True)
exp("v1.1 8.16 location token with preferred_username rejected", val(c,dict(cachd,preferred_username="pat"),"#/$defs/access_token_cachd"), True)
exp("token location_id as array", val(c,dict(cachd,location_id=[u()]),"#/$defs/access_token_cachd"), True)
exp("audit scope singular location_id", val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},scope={"partner_id":u(),"location_id":u()})), True)
exp("audit scope location_ids two locations ok", val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},scope={"partner_id":u(),"location_ids":[u(),u()]})), False)
for nm,ref,good_i,bad_i in [
 ("clock GET",'clock_get',{"now":"2026-11-02T12:00:00Z"},{"time":"2026-11-02T12:00:00Z"}),
 ("password violations",'password_violations',{"violations":["min_length","reused"]},{"violations":["too_short"]}),
 ("testid",'testid',"totp-code","totp_code"),
 ("testid hub tile",'testid',"hub-tile-cash_advance","hub-tile-"),
 ("totp form",'totp_form',{"totp_code":"123456","__RequestVerificationToken":"t"},{"code":"123456","__RequestVerificationToken":"t"}),
 ("agent timeout 3 s",'agent_timeout_config',{"AgentTimeout":"00:00:03"},{"AgentTimeout":3}),
 ("cage action path",'cage_action_path',"/cage/actions/id_scan","/cage/actions/refund"),
 ("cage nonce",'cage_nonce_response',{"nonce":"A"*22},{"nonce":"A"*21+"="}),
 ("cage action request",'cage_action_request',{"device_attestation":"a.b.c"},{"attestation":"a.b.c"}),
 ("cage action ok",'cage_action_ok',{"ok":True},{"ok":False}),
 ("cage action denied",'cage_action_denied',{"error":"attestation_invalid"},{"error":"forbidden"})]:
    exp(nm+" good", val(su,good_i,"#/$defs/"+ref), False)
    exp(nm+" bad", val(su,bad_i,"#/$defs/"+ref), True)
assert su["$defs"]["agent_timeout_config"]["properties"]["AgentTimeout"]["default"]=="00:00:03"
LI=lambda **kw: env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]},**kw)
exp("admin event location_ids [] ok", val(a,dict(LI(scope={"partner_id":u(),"location_ids":[]}),admin_type="super")), False)
exp("location event location_ids []", val(a,LI(scope={"partner_id":u(),"location_ids":[]})), True)
# [Confirmed DEC-084] cage work only for location users
DEN=lambda at: dict(env("auth.app_access.denied","denied",{"reason":"not_location_user"},target={"type":"app","id":"cash_advance"}),admin_type=at)
HO=lambda **kw: dict(env("auth.app.signed_in","success",{"method":"hub_handoff","auth_time":1,"amr":["pwd","mfa"]},target={"type":"app","id":"cash_advance"},action="login"),**kw)
exp("hand-off signed_in location user ok", val(a,HO()), False)
for at in ["super","partner"]:
    exp("not_location_user denied "+at+" ok", val(a,DEN(at)), False)
    exp("hand-off signed_in with admin_type "+at, val(a,HO(admin_type=at)), True)
    tok=dict(adm,admin_type=at) if at=="partner" else dict(sup)
    exp("cash advance token with admin_type "+at, val(c,dict(cachd,admin_type=at),"#/$defs/access_token_cachd"), True)
    exp("admin token as cash-advance aud "+at, val(c,dict(tok,aud="cash-advance-api"),"#/$defs/access_token_admin"), True)
exp("not_location_user without admin_type", val(a,{k:v for k,v in DEN("super").items() if k!="admin_type"}), True)
exp("cage refused body ok", val(su,{"error":"access_denied"},"#/$defs/cage_action_refused"), False)
exp("cage refused body leaks reason", val(su,{"error":"not_location_user"},"#/$defs/cage_action_refused"), True)
# [TL Decision 2026-11-02 8:31 PM] location_ids required without admin_type
exp("location event location_ids missing", val(a,LI(scope={"partner_id":u()})), True)
exp("location event scope missing", val(a,{k:v for k,v in LI().items() if k!="scope"}), True)
exp("admin event without location_ids ok", val(a,dict(LI(scope={"partner_id":u()}),admin_type="partner")), False)
# [Confirmed DEC-085] recovery_reenroll sessions
exp("recovery_session denied ok", val(a,env("auth.app_access.denied","denied",{"reason":"recovery_session"},target={"type":"app","id":"cash_advance"},session_kind="recovery_reenroll")), False)
exp("hand-off from recovery session", val(a,HO(session_kind="recovery_reenroll")), True)
exp("app launch from recovery session", val(a,dict(HO(),session_kind="recovery_reenroll",details={"method":"interactive","auth_time":1,"amr":["pwd"]})), True)
exp("app sign-in pwd+otp+mfa ok", val(a,dict(HO(),details={"method":"interactive","auth_time":1,"amr":["pwd","otp","mfa"]})), False)
exp("id token amr [pwd] normal session ok", val(c,dict(idt,amr=["pwd"]),"#/$defs/id_token_code"), False)
exp("admin token amr [pwd] normal session ok", val(c,dict(sup,amr=["pwd"]),"#/$defs/access_token_admin"), False)
exp("audit reason unknown recovery", val(a,env("auth.app_access.denied","denied",{"reason":"recovery"},target={"type":"app","id":"x"})), True)
exp("mfa recovery_code login ok", True and val(a,env("auth.login.succeeded","success",{"provider_kind":"database","amr":["pwd"]})), False)
# [TL Decision 2026-11-02 8:31 PM] re-sign-in and admin sign-in ids; provisional app_codes stay data
for t in ["page-resign-in","field-resign-in-username","error-resign-in","page-admin-sign-in","field-admin-recovery-code","error-admin-password","hub-tile-back_office","hub-tile-reports","hub-tile-some_future_app"]:
    exp("testid "+t+" ok", val(su,t,"#/$defs/testid"), False)
for t in ["page-resign_in","field-admin-user","page-05","hub-tile-back-office","error-resign-in-x"]:
    exp("testid "+t, val(su,t,"#/$defs/testid"), True)
# [TL Decision 2026-11-02 8:35 PM] session_kind
R="recovery_reenroll"
exp("cachd token session_kind recovery_reenroll", val(c,dict(cachd,session_kind=R),"#/$defs/access_token_cachd"), True)
exp("admin token session_kind recovery_reenroll", val(c,dict(sup,session_kind=R),"#/$defs/access_token_admin"), True)
exp("id token session_kind recovery_reenroll", val(c,dict(idt,session_kind=R),"#/$defs/id_token_code"), True)
exp("token session_kind missing", val(c,{k:v for k,v in cachd.items() if k!="session_kind"},"#/$defs/access_token_cachd"), True)
exp("token session_kind other value", val(c,dict(cachd,session_kind="recovery"),"#/$defs/access_token_cachd"), True)
exp("app sign-in normal amr [pwd] ok", val(a,dict(HO(),details={"method":"interactive","auth_time":1,"amr":["pwd"]})), False)
exp("app sign-in session_kind missing", val(a,{k:v for k,v in HO().items() if k!="session_kind"}), True)
exp("recovery_session reason with normal session", val(a,env("auth.app_access.denied","denied",{"reason":"recovery_session"},target={"type":"app","id":"cash_advance"})), True)
exp("audit envelope session_kind other value", val(a,dict(LI(),session_kind="recovery")), True)
exp("audit login event without session_kind ok", val(a,{k:v for k,v in LI().items() if k!="session_kind"}), False)
# [TL Decision 2026-11-02 8:37 PM] re-enrolment audit events
U={"type":"user","id":u()}
RD={"method":"totp","old_factor_revoked":True,"old_recovery_codes_revoked":True}
RE=lambda **kw: env("auth.mfa.reenrolled","success",dict(RD),target=U,session_kind="recovery_reenroll",**kw)
CI=lambda det={"count":10},**kw: env("auth.mfa.recovery_codes_issued","success",det,target=U,**dict({"session_kind":"recovery_reenroll"},**kw))
exp("reenrolled ok", val(a,RE()), False)
exp("reenrolled session_kind normal", val(a,dict(RE(),session_kind="normal")), True)
exp("reenrolled session_kind missing", val(a,{k:v for k,v in RE().items() if k!="session_kind"}), True)
exp("reenrolled old factor not revoked", val(a,dict(RE(),details=dict(RD,old_factor_revoked=False))), True)
exp("reenrolled old codes not revoked", val(a,dict(RE(),details=dict(RD,old_recovery_codes_revoked=False))), True)
exp("reenrolled target not user", val(a,dict(RE(),target={"type":"app","id":"cash_advance"})), True)
exp("codes_issued ok", val(a,CI()), False)
exp("codes_issued carrying codes", val(a,CI({"count":2,"codes":["a","b"]})), True)
exp("codes_issued missing count", val(a,CI({})), True)
exp("codes_issued count 0", val(a,CI({"count":0})), True)
exp("codes_issued count string", val(a,CI({"count":"10"})), True)
# [Confirmed OQ-40 partial] session cap change audit
CAP=lambda det={"old_value":"12:00:00","new_value":"10:00:00"},**kw: env("auth.config.session_cap_changed","success",det,target={"type":"config","id":"LoginService:Session:AbsoluteLifetime"},**kw)
exp("cap change by super ok", val(a,CAP(admin_type="super")), False)
exp("cap change by partner ok", val(a,CAP(admin_type="partner")), False)
exp("cap change by non-admin (no admin_type)", val(a,CAP()), True)
exp("cap change by location admin", val(a,CAP(admin_type="location")), True)
exp("cap change missing old_value", val(a,CAP({"new_value":"10:00:00"},admin_type="super")), True)
exp("cap change missing new_value", val(a,CAP({"old_value":"12:00:00"},admin_type="super")), True)
exp("cap change missing actor", val(a,{k:v for k,v in CAP(admin_type="super").items() if k!="actor"}), True)
exp("cap change actor user_id null", val(a,dict(CAP(admin_type="super"),actor={"user_id":None})), True)
exp("cap change wrong setting", val(a,dict(CAP(admin_type="super"),target={"type":"config","id":"Other"})), True)
# [Confirmed DEC-087] session ends after re-enrolment
SR=lambda reason="reenrolled",**kw: env("auth.session.revoked","success",{"reason":reason},**kw)
exp("session revoked reenrolled ok", val(a,SR(session_kind="recovery_reenroll")), False)
exp("session revoked reenrolled on normal session", val(a,SR()), True)
exp("cage token after re-enrol without fresh sign-in", val(c,dict(cachd,session_kind="recovery_reenroll",amr=["pwd","otp"]),"#/$defs/access_token_cachd"), True)
exp("hand-off after re-enrol without fresh sign-in", val(a,HO(session_kind="recovery_reenroll")), True)
exp("cage token after fresh normal sign-in ok", val(c,dict(cachd,amr=["pwd","otp"]),"#/$defs/access_token_cachd"), False)
# [TL Decision 2026-11-02 8:39 PM] config change denied
CD=lambda det={"setting":"LoginService:Session:AbsoluteLifetime","attempted_value":"10:00:00","reason":"not_admin"},**kw: env("auth.config.change_denied","denied",det,target={"type":"config","id":"LoginService:Session:AbsoluteLifetime"},**kw)
exp("config change denied ok", val(a,CD()), False)
exp("config change denied missing reason", val(a,CD({})), True)
exp("config change denied other reason", val(a,CD({"reason":"nope"})), True)
exp("config change denied missing actor", val(a,{k:v for k,v in CD().items() if k!="actor"}), True)
exp("config change denied missing setting", val(a,dict(CD(),target={"type":"config"})), True)
# [TL Decision 2026-11-02 8:48 PM]
MF=lambda det={"method":"totp","step":"reenroll"},**kw: env("auth.mfa.failed","failure",det,target=U,**kw)
CDD=lambda **o: dict({"setting":"LoginService:Session:AbsoluteLifetime","attempted_value":"10:00:00","reason":"not_admin"},**o)
exp("CAP04 password field in change_denied details", val(a,CD(CDD(password="x"))), True)
exp("change_denied secret field", val(a,CD(CDD(secret="x"))), True)
exp("change_denied missing attempted_value", val(a,CD({k:v for k,v in CDD().items() if k!="attempted_value"})), True)
exp("change_denied missing details.setting", val(a,CD({k:v for k,v in CDD().items() if k!="setting"})), True)
exp("change_denied bad reason", val(a,CD(CDD(reason="denied"))), True)
exp("change_denied partner without partner_id", val(a,CD(CDD(reason="wrong_partner"),admin_type="partner",scope={"location_ids":[]})), True)
exp("change_denied wrong_partner without admin_type", val(a,CD(CDD(reason="wrong_partner"))), True)
exp("change_denied not_admin with admin_type", val(a,CD(CDD(),admin_type="super")), True)
exp("change_denied not_admin ok", val(a,CD()), False)
exp("change_denied wrong_partner ok", val(a,CD(CDD(reason="wrong_partner"),admin_type="partner",scope={"partner_id":u(),"location_ids":[]})), False)
exp("change_denied out_of_range ok", val(a,CD(CDD(reason="out_of_range"),admin_type="super",scope={"location_ids":[]})), False)
exp("reenroll mfa.failed rate_limited ok", val(a,MF({"method":"totp","step":"reenroll","reason":"rate_limited"},session_kind="recovery_reenroll")), False)
exp("rate_limited without session_kind", val(a,MF({"method":"totp","step":"reenroll","reason":"rate_limited"})), True)
exp("rate_limited without step", val(a,MF({"method":"totp","reason":"rate_limited"},session_kind="recovery_reenroll")), True)
exp("rate_limited on mfa.succeeded", val(a,env("auth.mfa.succeeded","success",{"method":"totp","step":"reenroll","reason":"rate_limited"},target=U,session_kind="recovery_reenroll")), True)
exp("mfa.failed other reason", val(a,MF({"method":"totp","step":"reenroll","reason":"x"},session_kind="recovery_reenroll")), True)
exp("reenroll mfa.failed totp_code echo", val(a,MF({"method":"totp","step":"reenroll","totp_code":"123456"},session_kind="recovery_reenroll")), True)
# [TL Decision 2026-11-02 8:41 PM, SA ratification] re-enrolment events carry session_kind
MF=lambda det={"method":"totp","step":"reenroll"},**kw: env("auth.mfa.failed","failure",det,target=U,**kw)
exp("codes_issued session_kind missing", val(a,{k:v for k,v in CI().items() if k!="session_kind"}), True)
exp("codes_issued first enrolment session_kind normal ok", val(a,CI(session_kind="normal")), False)  # [TL Decision 2026-11-02 8:42 PM]
exp("codes_issued session_kind other value", val(a,CI(session_kind="recovery")), True)
exp("reenroll mfa.failed ok", val(a,MF(session_kind="recovery_reenroll")), False)
exp("reenroll mfa.failed session_kind missing", val(a,MF()), True)
exp("reenroll mfa.failed session_kind normal", val(a,MF(session_kind="normal")), True)
exp("reenroll step on mfa.succeeded", val(a,env("auth.mfa.succeeded","success",{"method":"totp","step":"reenroll"},target=U,session_kind="recovery_reenroll")), True)
exp("sign-in mfa.failed without step ok", val(a,MF({"method":"totp"})), False)
print("v1-d4 checks:", "ALL PASS" if not FAIL else "FAILED: %s" % FAIL)
sys.exit(1 if FAIL else 0)
