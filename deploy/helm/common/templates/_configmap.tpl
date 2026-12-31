{{- define "commerce.configmap" -}}
apiVersion: v1
kind: ConfigMap
metadata:
  {{- /* Per instance, so the canary release owns its own (§15.3 ownership). */}}
  name: {{ include "commerce.instanceName" . }}-config
  labels:
    {{- include "commerce.labels" . | nindent 4 }}
data:
  {{- include "commerce.config" . | nindent 2 }}
  {{- $reread := .Values.suspendable }}
  {{- range $block := splitList "," (include "commerce.reloaded" .) }}
  {{- $reread = or $reread (index $.Values $block) }}
  {{- end }}
  {{- if $reread }}
  {{- /* The kubelet swaps a mounted ConfigMap through a symlink, which inotify
  misses; polling sees it (ADR-113, ADR-119). */}}
  DOTNET_USE_POLLING_FILE_WATCHER: "true"
  {{- end }}
{{- end -}}
