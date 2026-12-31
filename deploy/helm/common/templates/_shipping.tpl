{{- /* Removed with: Shipping */}}

{{- define "commerce.shipping.config" -}}
{{- if (.Values.carrier).enabled }}
{{- /* §3.2's carrier, with HTTPS unconditionally, which
`commerce.requireUrl` argues. */}}
Carrier__BaseUrl: {{ include "commerce.requireUrl" (list .Values.carrier.baseUrl "carrier.baseUrl is required when carrier.enabled: Shipping's carrier registration reads it eagerly and throws naming the key, so the host does not start (§15.4).") | quote }}
{{- end }}
{{- if (.Values.addressSource).enabled }}
{{- /* ADR-052's address read, of a peer in the cluster. */}}
AddressSource__BaseUrl: {{ include "commerce.requirePeerUrl" (list .Values.addressSource.baseUrl "addressSource.baseUrl" "addressSource.baseUrl is required when addressSource.enabled: the worker resolves the address owner eagerly (ADR-052) and does not start without it (§15.4).") | quote }}
{{- end }}
{{- if (.Values.fulfilment).enabled }}
{{- /* ADR-052's give-up age for a pending shipment; FulfilmentOptions owns its range. */}}
Fulfilment__GiveUpAge: {{ include "commerce.timeSpan" (list .Values.fulfilment.giveUpAge "fulfilment.giveUpAge" "fulfilment.giveUpAge is required when fulfilment.enabled: ADR-052 makes the give-up age a value the deployment is given, and FulfilmentOptions refuses to boot without it." "FulfilmentOptions binds it at start (ADR-052).") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.shipping.refusals" -}}
{{- if and (or (.Values.carrier).apiKeySecretRef (.Values.carrier).baseUrl) (not (.Values.carrier).enabled) }}
{{- fail "carrier.enabled is false but a carrier setting is set. Shipping reads both carrier keys eagerly (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (.Values.addressSource).baseUrl (not (.Values.addressSource).enabled) }}
{{- fail "addressSource.enabled is false but addressSource.baseUrl is set. The worker resolves ADR-052's address owner at startup, so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (.Values.fulfilment).giveUpAge (not (.Values.fulfilment).enabled) }}
{{- fail "fulfilment.enabled is false but fulfilment.giveUpAge is set. FulfilmentOptions is validated at start (ADR-052), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (.Values.carrier).enabled (ne .Chart.Name "shipping") }}
{{- fail (printf "carrier.enabled is true on the %s chart, and only shipping books with a carrier (§3.2). This would mount the carrier's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- end -}}

{{- define "commerce.shipping.env" -}}
{{- if (.Values.carrier).enabled }}
- name: Carrier__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.carrier.apiKeySecretRef.name "carrier.apiKeySecretRef.name is required when carrier.enabled. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list .Values.carrier.apiKeySecretRef.key "carrier.apiKeySecretRef.key is required when carrier.enabled.") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.shipping.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- if (.Values.carrier).enabled }}
{{ include "commerce.networkPolicyEgress" (list ($np.carrier).to "carrier.to" "carrier.enabled says this host calls the carrier (§3.2)." (($np.carrier).port | default (include "commerce.urlPort" .Values.carrier.baseUrl))) }}
{{- end }}
{{- end -}}
