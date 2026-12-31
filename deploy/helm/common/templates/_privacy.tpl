{{- /* Removed with: Privacy */}}

{{- define "commerce.privacy.config" -}}
{{- if (.Values.privacy).enabled }}
{{- /* ADR-092's holders and ADR-287's for a worker, one indexed key each as §15.4
spells a list, and the service level. The customer's set is not defaulted: it
decides when a request closes. The name rule is the host's
(ErasureRequest.IsResponderName), checked here so a mistake fails the render. */}}
{{- $responders := (.Values.privacy).responders | default list }}
{{- $workers := (.Values.privacy).workerResponders | default list }}
{{- if and (kindIs "slice" $responders) (not $responders) }}
{{- fail "privacy.responders must name at least one holder: a request closes when every holder in the set has answered (ADR-092), and the host refuses an empty set at start." }}
{{- end }}
{{- range $set := list (list "privacy.responders" "Privacy__Responders" $responders "ADR-092") (list "privacy.workerResponders" "Privacy__WorkerResponders" $workers "ADR-287") }}
{{- $path := index $set 0 }}
{{- $names := index $set 2 }}
{{- $adr := index $set 3 }}
{{- if not (kindIs "slice" $names) }}
{{- fail (printf "%s is not a list. %s's holders render one indexed key per name, as §15.4 spells a list." $path $adr) }}
{{- end }}
{{- $seen := dict }}
{{- range $i, $responder := $names }}
{{- $name := include "commerce.require" (list $responder (printf "%s[%d] is blank: each entry is a holder whose answer a request waits for (%s)." $path $i $adr)) }}
{{- if not (regexMatch "^[a-z0-9][a-z0-9-]{0,31}$" $name) }}
{{- fail (printf "%s[%d] is %q, which is not a holder name the host will accept: lower-case letters, digits and hyphens, at most 32, not starting with a hyphen (%s)." $path $i $name $adr) }}
{{- end }}
{{- if hasKey $seen $name }}
{{- fail (printf "%s names %q twice (%s)." $path $name $adr) }}
{{- end }}
{{- $_ := set $seen $name true }}
{{ index $set 1 }}__{{ $i }}: {{ $name | quote }}
{{- end }}
{{- if gt (len (join "," $names)) 400 }}
{{- fail (printf "%s together are over 400 characters, the width a request stores the set in (%s)." $path $adr) }}
{{- end }}
{{- end }}
Privacy__CompletionSlo: {{ include "commerce.timeSpan" (list .Values.privacy.completionSlo "privacy.completionSlo" "privacy.completionSlo is required when privacy.enabled: it is the adopter's reading of the law (ADR-053), and the host refuses to boot without it." "PrivacyOptions binds it at start (ADR-092).") | quote }}
{{- if $workers }}
Privacy__WorkerRetentionLimit: {{ include "commerce.timeSpan" (list .Values.privacy.workerRetentionLimit "privacy.workerRetentionLimit" "privacy.workerRetentionLimit is required when privacy.workerResponders names a holder: it is the adopter's reading of the law (ADR-053), and 00:00:00 is none (ADR-287)." "PrivacyOptions binds it at start (ADR-276).") | quote }}
{{- else if (.Values.privacy).workerRetentionLimit }}
{{- fail "privacy.workerRetentionLimit is set and privacy.workerResponders names nobody it is for; the host refuses one over zero at start (ADR-287)." }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "commerce.privacy.refusals" -}}
{{- if and (or (.Values.privacy).responders (.Values.privacy).completionSlo (.Values.privacy).workerResponders (.Values.privacy).workerRetentionLimit) (not (.Values.privacy).enabled) }}
{{- fail "privacy.enabled is false but a privacy setting is set. PrivacyOptions is validated at start (ADR-092), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (.Values.privacy).enabled (ne .Chart.Name "privacy") }}
{{- fail (printf "privacy.enabled is true on the %s chart, and only privacy tracks an erasure request (ADR-092). This would hand a service the holder set that decides when a person's data counts as gone." .Chart.Name) }}
{{- end }}
{{- end -}}
