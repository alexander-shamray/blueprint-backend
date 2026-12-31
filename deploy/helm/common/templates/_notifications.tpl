{{- /* Removed with: Notifications */}}

{{- /* The push providers this chart calls: each platform its apps name for which
it carries a provider block, comma-joined, empty on a chart with none (ADR-118). */}}
{{- define "commerce.pushProviders" -}}
{{- $platforms := list -}}
{{- range (.Values.push).apps }}{{- $platforms = append $platforms (toString .platform) -}}{{- end -}}
{{- $out := list -}}
{{- if and .Values.fcm (has "fcm" $platforms) }}{{- $out = append $out "fcm" -}}{{- end -}}
{{- if and .Values.apns (has "apns" $platforms) }}{{- $out = append $out "apns" -}}{{- end -}}
{{- join "," $out -}}
{{- end -}}

{{- /* A provider value that lands in a URL, a claim or a header, so one printable
word: list (value, key). */}}
{{- define "commerce.pushWord" -}}
{{- include "commerce.requireString" . -}}
{{- $value := include "commerce.require" (list (index . 0) (printf "%s is required while push.apps names its platform: the worker validates it at start (§15.4)." (index . 1))) -}}
{{- if not (regexMatch "^[!-~]+$" $value) }}
{{- fail (printf "%s is %q, which is not one printable ASCII word: it lands in a URL, a claim or a header (§15.4)." (index . 1) $value) }}
{{- end -}}
{{- $value -}}
{{- end -}}

{{- define "commerce.notifications.config" -}}
{{- if (.Values.mail).enabled }}
{{- /* The relay's five Config keys (§15.4); its password is commerce.env's. A chart
sets no environment, so Production is what runs, where the host refuses plain
or anonymous submission: StartTls and a user name are therefore required. */}}
{{- $mail := .Values.mail }}
{{- $host := include "commerce.require" (list $mail.host "mail.host is required when mail.enabled: the relay is a value the deployment is given (ADR-053), and MailOptions refuses to boot without it (§15.4).") }}
{{- if not (regexMatch "^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*$" $host) }}
{{- fail (printf "mail.host is %q, which is not a host name this chart will accept: letters, digits, hyphens and dots, with no scheme, port or path — the port is mail.port (§15.4)." $host) }}
{{- end }}
{{- $port := include "commerce.require" (list $mail.port "mail.port is required when mail.enabled: MailOptions marks it [Required] (§15.4).") }}
{{- if or (not (regexMatch "^[0-9]+$" $port)) (lt (atoi $port) 1) (gt (atoi $port) 65535) }}
{{- fail (printf "mail.port is %q, which is not a port: a whole number in 1-65535 (§15.4)." $port) }}
{{- end }}
{{- $from := include "commerce.require" (list $mail.from "mail.from is required when mail.enabled: it is the one sender every message carries and the domain each Message-ID is minted under (§15.4).") }}
{{- /* A quoted string may hold a comma, an @ or an escaped quote, so each is set aside first; a quote left over is unbalanced. */}}
{{- if not (regexMatch "^[^,;\\r\\n@\"]*@[^,;\\r\\n@\"]+$" (regexReplaceAll "\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"" $from "")) }}
{{- fail (printf "mail.from is %q, which is not one mailbox this chart will accept: one address with one @, optionally behind a display name, and no second address. MailOptions parses it at start (§15.4)." $from) }}
{{- end }}
{{- $security := include "commerce.require" (list $mail.security "mail.security is required when mail.enabled: MailOptions marks it [Required] (§15.4).") }}
{{- if ne $security "StartTls" }}
{{- fail (printf "mail.security is %q, and this chart accepts StartTls alone: the host refuses None outside Development, and a chart sets no environment, so Production is what runs (§15.4)." $security) }}
{{- end }}
{{- include "commerce.requireString" (list $mail.userName "mail.userName") }}
{{- $userName := include "commerce.require" (list $mail.userName "mail.userName is required when mail.enabled: the host refuses anonymous submission outside Development, and the password beside it is mail.passwordSecretRef (§15.4).") }}
Mail__Host: {{ $host | quote }}
Mail__Port: {{ $port | quote }}
Mail__From: {{ $from | quote }}
Mail__Security: {{ $security | quote }}
Mail__UserName: {{ $userName | quote }}
{{- end }}
{{- if (.Values.contactSource).enabled }}
{{- /* ADR-052's contact read. Keycloak can serve its admin API on a hostname of its
own, so the base is not derived from the authority; HTTPS unconditionally, as
`commerce.requireUrl` argues. The realm is the authority's, because the realm
whose users are read is the one that issues this host's token. */}}
ContactSource__BaseUrl: {{ include "commerce.requireUrl" (list .Values.contactSource.baseUrl "contactSource.baseUrl is required when contactSource.enabled: the worker reads it eagerly (ADR-052) and does not start without it (§15.4).") | quote }}
{{- $realm := include "commerce.require" (list .Values.contactSource.realm "contactSource.realm is required when contactSource.enabled: the worker builds its admin path from it at start (§15.4).") }}
{{- if or (not (regexMatch "^[A-Za-z0-9._-]+$" $realm)) (eq $realm ".") (eq $realm "..") }}
{{- fail (printf "contactSource.realm is %q, which is not a realm name this chart will accept: one path segment of letters, digits, dots, hyphens and underscores (§15.4)." $realm) }}
{{- end }}
{{- $issuer := base (trimSuffix "/" (toString .Values.identity.authority)) }}
{{- if ne $realm $issuer }}
{{- fail (printf "contactSource.realm is %q and identity.authority names the realm %q: the realm whose users this host reads is the one that issues its token (ADR-052), so the two must agree." $realm $issuer) }}
{{- end }}
ContactSource__Realm: {{ $realm | quote }}
{{- end }}
{{- if (.Values.delivery).enabled }}
{{- /* ADR-052's give-up age for a waiting notification; DeliveryOptions owns its range. */}}
Delivery__GiveUpAge: {{ include "commerce.timeSpan" (list .Values.delivery.giveUpAge "delivery.giveUpAge" "delivery.giveUpAge is required when delivery.enabled: ADR-052's give-up age is a value the deployment is given, and DeliveryOptions refuses to boot without it." "DeliveryOptions binds it at start (ADR-052).") | quote }}
{{- end }}
{{- /* The providers the worker registers for the platforms its apps name, each
over HTTPS unconditionally, as `commerce.requireUrl` argues; its signing key is
commerce.env's. A chart with no provider block, the BFF's, renders none. */}}
{{- $providers := splitList "," (include "commerce.pushProviders" .) }}
{{- if has "fcm" $providers }}
Fcm__BaseUrl: {{ include "commerce.requireUrl" (list .Values.fcm.baseUrl "fcm.baseUrl is required while push.apps names an fcm app: the worker registers FCM's provider and validates FcmOptions at start (§15.4).") | quote }}
Fcm__TokenUri: {{ include "commerce.requireUrl" (list .Values.fcm.tokenUri "fcm.tokenUri is required while push.apps names an fcm app: the signed assertion is exchanged there (§15.4).") | quote }}
Fcm__ProjectId: {{ include "commerce.pushWord" (list .Values.fcm.projectId "fcm.projectId") | quote }}
Fcm__ClientEmail: {{ include "commerce.pushWord" (list .Values.fcm.clientEmail "fcm.clientEmail") | quote }}
{{- end }}
{{- if has "apns" $providers }}
Apns__BaseUrl: {{ include "commerce.requireUrl" (list .Values.apns.baseUrl "apns.baseUrl is required while push.apps names an apns app: the worker registers APNs' provider and validates ApnsOptions at start (§15.4).") | quote }}
Apns__TeamId: {{ include "commerce.pushWord" (list .Values.apns.teamId "apns.teamId") | quote }}
Apns__KeyId: {{ include "commerce.pushWord" (list .Values.apns.keyId "apns.keyId") | quote }}
{{- end }}
{{- /* ADR-270's provider, over HTTPS unconditionally, as `commerce.requireUrl` argues; its key is
commerce.env's. Empty is a deployment that writes no SMS notice (ADR-285). */}}
{{- if (.Values.sms).baseUrl }}
Sms__BaseUrl: {{ include "commerce.requireUrl" (list .Values.sms.baseUrl "sms.baseUrl names the provider every number and the key are sent to.") | quote }}
{{- end }}
{{- /* ADR-296's second provider, on the first's terms and only beside it, which the host refuses to start without. */}}
{{- if ((.Values.sms).fallback).baseUrl }}
{{- if not .Values.sms.baseUrl }}
{{- fail "sms.fallback.baseUrl names a second SMS provider while sms.baseUrl names none, and the worker refuses to start with a second and no first (ADR-296)." }}
{{- end }}
Sms__Fallback__BaseUrl: {{ include "commerce.requireUrl" (list .Values.sms.fallback.baseUrl "sms.fallback.baseUrl names the second provider every number handed on and its key are sent to.") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.notifications.refusals" -}}
{{- if and (or (.Values.mail).host (.Values.mail).port (.Values.mail).from (.Values.mail).security (.Values.mail).userName (.Values.mail).passwordSecretRef) (not (.Values.mail).enabled) }}
{{- fail "mail.enabled is false but a mail setting is set. The worker reads the relay's keys eagerly (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (or (.Values.contactSource).baseUrl (.Values.contactSource).realm) (not (.Values.contactSource).enabled) }}
{{- fail "contactSource.enabled is false but a contactSource setting is set. The worker reads ADR-052's contact source at startup, so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (.Values.delivery).giveUpAge (not (.Values.delivery).enabled) }}
{{- fail "delivery.enabled is false but delivery.giveUpAge is set. DeliveryOptions is validated at start (ADR-052), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (or .Values.fcm .Values.apns) (ne .Chart.Name "notifications") }}
{{- fail (printf "fcm or apns is set on the %s chart, and only notifications sends a push (ADR-118). This would mount a provider's signing key into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and .Values.sms (ne .Chart.Name "notifications") }}
{{- fail (printf "sms is set on the %s chart, and only notifications sends an SMS (ADR-270). This would mount the provider's key into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (.Values.mail).enabled (ne .Chart.Name "notifications") }}
{{- fail (printf "mail.enabled is true on the %s chart, and only notifications submits to a relay (§3.2). This would mount the relay's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- end -}}

{{- define "commerce.notifications.env" -}}
{{- if (.Values.mail).enabled }}
- name: Mail__Password
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.mail.passwordSecretRef).name "mail.passwordSecretRef.name is required when mail.enabled. The password is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.mail.passwordSecretRef).key "mail.passwordSecretRef.key is required when mail.enabled.") | quote }}
{{- end }}
{{- $providers := splitList "," (include "commerce.pushProviders" .) }}
{{- if has "fcm" $providers }}
- name: Fcm__PrivateKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.fcm.privateKeySecretRef).name "fcm.privateKeySecretRef.name is required while push.apps names an fcm app. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.fcm.privateKeySecretRef).key "fcm.privateKeySecretRef.key is required while push.apps names an fcm app.") | quote }}
{{- end }}
{{- if has "apns" $providers }}
- name: Apns__PrivateKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.apns.privateKeySecretRef).name "apns.privateKeySecretRef.name is required while push.apps names an apns app. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.apns.privateKeySecretRef).key "apns.privateKeySecretRef.key is required while push.apps names an apns app.") | quote }}
{{- end }}
{{- if (.Values.sms).baseUrl }}
- name: Sms__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.sms.apiKeySecretRef).name "sms.apiKeySecretRef.name is required while sms.baseUrl names a provider. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.sms.apiKeySecretRef).key "sms.apiKeySecretRef.key is required while sms.baseUrl names a provider.") | quote }}
{{- end }}
{{- if ((.Values.sms).fallback).baseUrl }}
- name: Sms__Fallback__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.sms.fallback.apiKeySecretRef).name "sms.fallback.apiKeySecretRef.name is required while sms.fallback.baseUrl names a second provider. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.sms.fallback.apiKeySecretRef).key "sms.fallback.apiKeySecretRef.key is required while sms.fallback.baseUrl names a second provider.") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.notifications.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- if and (.Values.contactSource).enabled (not ($np.identity).port) (ne (include "commerce.urlPort" .Values.contactSource.baseUrl) (include "commerce.urlPort" .Values.identity.authority)) }}
{{ include "commerce.networkPolicyEgress" (list ($np.identity).to "identity.to" "contactSource reads Keycloak's admin API (ADR-052)." (include "commerce.urlPort" .Values.contactSource.baseUrl)) }}
{{- end }}
{{- if (.Values.mail).enabled }}
{{ include "commerce.networkPolicyEgress" (list ($np.mail).to "mail.to" "mail.enabled says this host submits to the relay." (($np.mail).port | default .Values.mail.port | toString)) }}
{{- end }}
{{- /* Each port read from the provider addresses the worker is given, as ADR-065 reads every third
party's (ADR-124), so an address on another port moves its rule; one stated wins, and duplicates are one rule. */}}
{{- $providers := splitList "," (include "commerce.pushProviders" .) }}
{{- $pushPorts := list }}
{{- if has "fcm" $providers }}
{{- $pushPorts = append (append $pushPorts (include "commerce.urlPort" .Values.fcm.baseUrl)) (include "commerce.urlPort" .Values.fcm.tokenUri) }}
{{- end }}
{{- if has "apns" $providers }}
{{- $pushPorts = append $pushPorts (include "commerce.urlPort" .Values.apns.baseUrl) }}
{{- end }}
{{- if and ($np.push).port $pushPorts }}
{{- $pushPorts = list (($np.push).port | toString) }}
{{- end }}
{{- range $port := uniq $pushPorts }}
{{ include "commerce.networkPolicyEgress" (list ($np.push).to "push.to" "push.apps names a platform whose provider this host calls (ADR-124)." $port) }}
{{- end }}
{{- if (.Values.sms).baseUrl }}
{{ include "commerce.networkPolicyEgress" (list ($np.sms).to "sms.to" "sms.baseUrl names the SMS provider this host calls (ADR-285)." (($np.sms).port | default (include "commerce.urlPort" .Values.sms.baseUrl))) }}
{{- end }}
{{- if ((.Values.sms).fallback).baseUrl }}
{{ include "commerce.networkPolicyEgress" (list ($np.smsFallback).to "smsFallback.to" "sms.fallback.baseUrl names the second SMS provider this host calls (ADR-297)." (($np.smsFallback).port | default (include "commerce.urlPort" .Values.sms.fallback.baseUrl))) }}
{{- end }}
{{- end -}}
