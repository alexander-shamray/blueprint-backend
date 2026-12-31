{{- /* Removed with: Catalog */}}

{{- define "commerce.catalog.config" -}}
{{- if and (.Values.objectStore).enabled (eq .Chart.Name "catalog") }}
{{- /* The public base a stored URL is built from (§10.8); the host refuses one that is not https, loopback excepted. */}}
ProductImages__Store__PublicBaseUrl: {{ include "commerce.requireUrl" (list .Values.objectStore.publicBaseUrl "objectStore.publicBaseUrl is required on the catalog chart when objectStore.enabled: it is where products/ is served from, and the stored image URL is built from it (§10.8).") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.catalog.refusals" -}}
{{- if and (.Values.objectStore).publicBaseUrl (ne .Chart.Name "catalog") }}
{{- fail "objectStore.publicBaseUrl is set on a chart that is not catalog. Only the service that stores a published image's URL builds it from a base (§10.8); on the BFF it would be a value nothing reads." }}
{{- end }}
{{- end -}}

{{- define "commerce.catalog.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- /* Only the service that reads the store dials it: the BFF signs a URL locally and the client
does the PUT, so an egress rule on its pods would be an opening nothing uses (ADR-106). */}}
{{- if and (.Values.objectStore).enabled (eq .Chart.Name "catalog") }}
{{ include "commerce.networkPolicyEgress" (list ($np.objectStore).to "objectStore.to" "objectStore.enabled says this host reaches the object store (ADR-106)." (($np.objectStore).port | default (include "commerce.urlPort" .Values.objectStore.endpoint))) }}
{{- end }}
{{- end -}}
