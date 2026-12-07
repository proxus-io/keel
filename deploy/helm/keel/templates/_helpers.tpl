{{- define "keel.fullname" -}}
{{- if contains .Chart.Name .Release.Name -}}{{ .Release.Name | trunc 63 | trimSuffix "-" }}{{- else -}}{{ printf "%s-%s" .Release.Name .Chart.Name | trunc 63 | trimSuffix "-" }}{{- end -}}
{{- end -}}

{{- define "keel.labels" -}}
app.kubernetes.io/name: {{ .Chart.Name }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Values.image.tag | default .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version }}
{{- end -}}

{{- define "keel.selector" -}}
app.kubernetes.io/name: {{ .Chart.Name }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/component: host
{{- end -}}

{{- define "keel.image" -}}
{{ .Values.image.repository }}:{{ .Values.image.tag | default .Chart.AppVersion }}
{{- end -}}

{{- define "keel.secretName" -}}
{{- .Values.existingSecret | default (printf "%s-secrets" (include "keel.fullname" .)) -}}
{{- end -}}

{{/* "Keel:Time:DefaultZone" -> Keel__Time__DefaultZone (the .NET environment variable form). */}}
{{- define "keel.envName" -}}
{{- . | replace ":" "__" -}}
{{- end -}}

{{/* Non-secret settings as an env list (hook Jobs cannot use the ConfigMap: hooks run before it exists on install). */}}
{{- define "keel.configEnv" -}}
{{- range $k, $v := .Values.config }}
- name: {{ include "keel.envName" $k }}
  value: {{ $v | toString | quote }}
{{- end }}
{{- end -}}

{{- define "keel.podSecurity" -}}
securityContext:
  {{- toYaml .Values.podSecurityContext | nindent 2 }}
{{- with .Values.imagePullSecrets }}
imagePullSecrets:
  {{- toYaml . | nindent 2 }}
{{- end }}
{{- end -}}
