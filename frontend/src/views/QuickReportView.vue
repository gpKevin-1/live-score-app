<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import * as signalR from '@microsoft/signalr'

const route = useRoute()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')

const courtOptions = [
      { value: 'court_1', label: '第 1 場地 (Court 1)' },
      { value: 'court_2', label: '第 2 場地 (Court 2)' },
      { value: 'court_3', label: '第 3 場地 (Court 3)' },
      { value: 'court_4', label: '第 4 場地 (Court 4)' }
]

const courtId = ref('court_1')
const matchId = ref('match_01')
const refereeName = ref('')
const teamAName = ref('')
const teamBName = ref('')
const setA = ref(0)
const setB = ref(0)
const scoreA = ref(0)
const scoreB = ref(0)
const duration = ref('00:00')
const status = ref('已結束')
const note = ref('')

const isSubmitting = ref(false)
const isSyncing = ref(false)
const isConnected = ref(false)
const submitMessage = ref('')
const submitError = ref('')
let connection = null

const sanitizeScore = (val) => Math.max(0, Math.min(99, Number.parseInt(val, 10) || 0))

const adjustScore = (side, delta) => {
      if (side === 'A') scoreA.value = sanitizeScore(scoreA.value + delta)
      else scoreB.value = sanitizeScore(scoreB.value + delta)
}

const winnerName = computed(() => {
      if (setA.value > setB.value) return teamAName.value || '隊伍 A'
      if (setB.value > setA.value) return teamBName.value || '隊伍 B'
      if (sanitizeScore(scoreA.value) > sanitizeScore(scoreB.value)) return teamAName.value || '隊伍 A'
      if (sanitizeScore(scoreB.value) > sanitizeScore(scoreA.value)) return teamBName.value || '隊伍 B'
      return '平手'
})

const parseDurationToSeconds = (text) => {
      const parts = String(text || '00:00').split(':')
      if (parts.length !== 2) return 0
      const mins = Number.parseInt(parts[0], 10) || 0
      const secs = Number.parseInt(parts[1], 10) || 0
      return Math.max(0, mins * 60 + secs)
}

const loadCourtPrefill = async () => {
      submitError.value = ''
      submitMessage.value = ''
      if (!connection || connection.state !== signalR.HubConnectionState.Connected) return

      isSyncing.value = true
      try {
        const state = await connection.invoke('GetCourtInfo', courtId.value)
        if (!state) return
        matchId.value = state.matchId || matchId.value
        refereeName.value = state.assignedAdmin || state.refereeName || ''
        teamAName.value = state.teamAName || ''
        teamBName.value = state.teamBName || ''
        scoreA.value = sanitizeScore(state.teamAScore)
        scoreB.value = sanitizeScore(state.teamBScore)
        setA.value = state.setA ?? 0
        setB.value = state.setB ?? 0
        const mins = Math.floor((state.elapsedSeconds ?? 0) / 60)
        const secs = (state.elapsedSeconds ?? 0) % 60
        duration.value = `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`
        status.value = '已結束'
      } catch (err) {
        console.error('帶入該場地資料失敗:', err)
      } finally {
        isSyncing.value = false
      }
}

onMounted(async () => {
      if (route.query.court) {
        courtId.value = String(route.query.court)
      }

      connection = new signalR.HubConnectionBuilder()
        .withUrl(hubUrl)
        .withAutomaticReconnect()
        .build()

      connection.onreconnected(() => {
        isConnected.value = true
      })
      connection.onclose(() => {
        isConnected.value = false
      })

      try {
        await connection.start()
        isConnected.value = true
        await connection.invoke('JoinCourt', courtId.value)
        await loadCourtPrefill()
      } catch (err) {
        isConnected.value = false
        console.error('SignalR 連線失敗:', err)
      }
})

onUnmounted(async () => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        try {
          await connection.invoke('LeaveCourt', courtId.value)
          await connection.stop()
        } catch {
          // 忽略卸載時斷線錯誤
        }
      }
})

const handleCourtChange = async () => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        await connection.invoke('JoinCourt', courtId.value)
      }
      await loadCourtPrefill()
}

const submitResultToManager = async () => {
      submitError.value = ''
      submitMessage.value = ''

      if (!teamAName.value.trim() || !teamBName.value.trim()) {
        submitError.value = '請先由大會帶入或設定雙方選手／隊伍名稱。'
        return
      }

      isSubmitting.value = true
      const finalScoreA = sanitizeScore(scoreA.value)
      const finalScoreB = sanitizeScore(scoreB.value)
      scoreA.value = finalScoreA
      scoreB.value = finalScoreB

      const elapsedSeconds = parseDurationToSeconds(duration.value)
      const now = new Date()
      const savedAt = `${now.getFullYear()}/${String(now.getMonth() + 1).padStart(2, '0')}/${String(now.getDate()).padStart(2, '0')} ${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`

      const payloadState = {
        courtId: courtId.value,
        matchId: matchId.value.trim() || courtId.value,
        refereeName: refereeName.value.trim(),
        assignedAdmin: refereeName.value.trim() || '裁判快速回報',
        teamAName: teamAName.value.trim(),
        teamBName: teamBName.value.trim(),
        teamAScore: finalScoreA,
        teamBScore: finalScoreB,
        setA: Math.max(0, Number(setA.value) || 0),
        setB: Math.max(0, Number(setB.value) || 0),
        currentSet: Math.max(1, (Number(setA.value) || 0) + (Number(setB.value) || 0)),
        server: 'A',
        status: '已結束',
        elapsedSeconds,
        isReadyForReferee: false
      }

      const historyRecord = {
        recordId: Date.now(),
        matchId: payloadState.matchId,
        courtId: payloadState.courtId,
        courtName: courtOptions.find((o) => o.value === payloadState.courtId)?.label || payloadState.courtId,
        assignedAdmin: payloadState.assignedAdmin,
        teamA: payloadState.teamAName,
        teamB: payloadState.teamBName,
        scoreA: payloadState.teamAScore,
        scoreB: payloadState.teamBScore,
        setA: payloadState.setA,
        setB: payloadState.setB,
        winner: winnerName.value,
        duration: duration.value || '00:00',
        logType: 'QUICK_REPORT',
        status: '已結束',
        note: note.value.trim(),
        savedAt
      }

      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/history`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(historyRecord)
        })
        if (!res.ok) throw new Error(`HTTP ${res.status}`)

        if (connection && connection.state === signalR.HubConnectionState.Connected) {
          await connection.invoke('UpdateScore', payloadState)
        }

        submitMessage.value = `已回報：${payloadState.teamAName} vs ${payloadState.teamBName}（勝方：${winnerName.value}）`
      } catch (err) {
        console.error('回報失敗:', err)
        submitError.value = '回報至大會紀錄失敗，請檢查後端 API 與連線狀態。'
      } finally {
        isSubmitting.value = false
      }
}
</script>

<template>
    <div class="px-page">
        <div class="px-poly-bg" aria-hidden="true"></div>

        <div class="px-shell">
            <header class="px-panel px-header">
                <div class="px-top-row">
                    <span class="px-status" :class="{ online: isConnected }">
                        {{ isConnected ? '■ ONLINE' : '■ RETRY' }}
                    </span>
                    <span class="px-id">{{ matchId }}</span>
                </div>

                <h1>完賽快速回報</h1>
                <p class="px-sub">僅開放「執法場地」「末局比分」「備註」可編輯</p>

                <div class="court-stack">
                    <label class="court-label">
                        <span>執法場地 [EDIT]</span>
                        <select v-model="courtId" @change="handleCourtChange" class="px-select">
                            <option v-for="opt in courtOptions" :key="opt.value" :value="opt.value">
                                {{ opt.label }}
                            </option>
                        </select>
                    </label>
                    <button type="button" class="px-btn-sync" :disabled="isSyncing" @click="loadCourtPrefill">
                        {{ isSyncing ? 'SYNCING...' : '↻ 帶入目前場地資料' }}
                    </button>
                </div>
            </header>

            <section class="px-meta-grid">
                <div class="px-panel px-meta-cell">
                    <span class="meta-k">裁判</span>
                    <span class="meta-v">{{ refereeName || 'LOCKED' }}</span>
                </div>
                <div class="px-panel px-meta-cell">
                    <span class="meta-k">耗時</span>
                    <span class="meta-v mono">{{ duration }}</span>
                </div>
                <div class="px-panel px-meta-cell">
                    <span class="meta-k">狀態</span>
                    <span class="meta-v">{{ status }}</span>
                </div>
            </section>

            <section class="px-teams-stack">
                <div class="px-panel team-block">
                    <div class="team-head">
                        <span class="team-badge a">P1 / A 隊</span>
                        <span class="set-tag">SET {{ setA }}</span>
                    </div>
                    <div class="team-locked">{{ teamAName || '尚未帶入隊伍 A' }}</div>

                    <div class="stepper">
                        <button type="button" class="px-step" aria-label="A 隊末局減 1" @click="adjustScore('A', -1)">-</button>
                        <label class="score-box a">
                            <span>末局比分 [EDIT]</span>
                            <input v-model.number="scoreA"
                                   type="number"
                                   inputmode="numeric"
                                   min="0"
                                   max="99" />
                        </label>
                        <button type="button" class="px-step plus" aria-label="A 隊末局加 1" @click="adjustScore('A', 1)">+</button>
                    </div>
                </div>

                <div class="px-panel team-block">
                    <div class="team-head">
                        <span class="team-badge b">P2 / B 隊</span>
                        <span class="set-tag">SET {{ setB }}</span>
                    </div>
                    <div class="team-locked">{{ teamBName || '尚未帶入隊伍 B' }}</div>

                    <div class="stepper">
                        <button type="button" class="px-step" aria-label="B 隊末局減 1" @click="adjustScore('B', -1)">-</button>
                        <label class="score-box b">
                            <span>末局比分 [EDIT]</span>
                            <input v-model.number="scoreB"
                                   type="number"
                                   inputmode="numeric"
                                   min="0"
                                   max="99" />
                        </label>
                        <button type="button" class="px-step plus" aria-label="B 隊末局加 1" @click="adjustScore('B', 1)">+</button>
                    </div>
                </div>
            </section>

            <section class="px-panel note-block">
                <label class="note-label">
                    <span>備註 [EDIT・棄權／傷退／特殊狀況]</span>
                    <input v-model="note"
                           type="text"
                           class="px-input"
                           placeholder="選填..." />
                </label>
            </section>

            <div class="px-panel winner-box">
                <span>WINNER</span>
                <strong>★ {{ winnerName }}</strong>
            </div>

            <p v-if="submitMessage" class="px-feedback ok">{{ submitMessage }}</p>
            <p v-if="submitError" class="px-feedback err">{{ submitError }}</p>
        </div>

        <div class="px-footer">
            <div class="px-footer-inner">
                <button type="button"
                        class="px-submit"
                        :disabled="isSubmitting"
                        @click="submitResultToManager">
                    {{ isSubmitting ? 'SENDING...' : '▲ 直接回報結果給大會' }}
                </button>
            </div>
        </div>
    </div>
</template>

<style scoped>
    .px-page {
        position: relative;
        min-height: 100dvh;
        background-color: #101827;
        background-image: linear-gradient(rgba(148, 163, 184, 0.08) 1px, transparent 1px), linear-gradient(90deg, rgba(148, 163, 184, 0.08) 1px, transparent 1px);
        background-size: 16px 16px;
        color: #f8fafc;
        padding: 14px 12px calc(100px + env(safe-area-inset-bottom));
        font-family: ui-monospace, 'Cascadia Mono', 'Segoe UI', system-ui, sans-serif;
        overflow-x: hidden;
    }

    .px-poly-bg {
        position: fixed;
        inset: 0;
        pointer-events: none;
        z-index: 0;
        background: linear-gradient(135deg, rgba(16, 185, 129, 0.22) 0%, transparent 42%), linear-gradient(315deg, rgba(59, 130, 246, 0.2) 0%, transparent 46%);
        clip-path: polygon(0 0, 100% 0, 100% 34%, 64% 58%, 24% 82%, 0 65%);
    }

    .px-shell {
        position: relative;
        z-index: 1;
        width: 100%;
        max-width: 480px;
        margin: 0 auto;
        display: flex;
        flex-direction: column;
        gap: 12px;
    }

    .px-panel {
        background: #182235;
        border: 3px solid #050811;
        box-shadow: 5px 5px 0 #050811;
        clip-path: polygon( 0 10px, 10px 0, calc(100% - 10px) 0, 100% 10px, 100% calc(100% - 10px), calc(100% - 10px) 100%, 10px 100%, 0 calc(100% - 10px) );
        padding: 14px;
    }

    .px-header {
        background: linear-gradient(160deg, #1f2e47 0%, #152033 100%);
    }

    .px-top-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 8px;
        margin-bottom: 8px;
    }

    .px-status {
        font-size: 11px;
        font-weight: 800;
        padding: 3px 8px;
        background: #3b1d24;
        color: #fda4af;
        border: 2px solid #050811;
    }

        .px-status.online {
            background: #12382b;
            color: #6ee7b7;
        }

    .px-id {
        font-size: 11px;
        color: #cbd5e1;
        background: #0b1120;
        padding: 3px 8px;
        border: 2px solid #050811;
    }

    .px-header h1 {
        margin: 0 0 4px;
        font-size: 21px;
        font-weight: 900;
        letter-spacing: 0.04em;
        color: #fef08a;
        text-shadow: 2px 2px 0 #050811;
    }

    .px-sub {
        margin: 0 0 12px;
        font-size: 12px;
        color: #94a3b8;
    }

    .court-stack {
        display: flex;
        flex-direction: column;
        gap: 8px;
    }

    .court-label {
        display: flex;
        flex-direction: column;
        gap: 5px;
        font-size: 11px;
        font-weight: 800;
        color: #6ee7b7;
    }

    .px-select {
        width: 100%;
        min-height: 46px;
        padding: 0 10px;
        background: #0b1120;
        color: #f8fafc;
        border: 2px solid #34d399;
        font-family: inherit;
        font-size: 14px;
        font-weight: 700;
    }

    .px-btn-sync {
        width: 100%;
        min-height: 42px;
        background: #334155;
        color: #f8fafc;
        border: 2px solid #050811;
        box-shadow: 3px 3px 0 #050811;
        font-family: inherit;
        font-size: 12px;
        font-weight: 800;
        cursor: pointer;
    }

        .px-btn-sync:active {
            transform: translate(2px, 2px);
            box-shadow: 1px 1px 0 #050811;
        }

    .px-meta-grid {
        display: grid;
        grid-template-columns: repeat(3, minmax(0, 1fr));
        gap: 8px;
        padding: 0;
        background: transparent;
        border: none;
        box-shadow: none;
        clip-path: none;
    }

    .px-meta-cell {
        padding: 9px 10px;
        background: #121b2b;
        display: flex;
        flex-direction: column;
        gap: 2px;
        min-width: 0;
    }

    .meta-k {
        font-size: 10px;
        color: #64748b;
        font-weight: 800;
    }

    .meta-v {
        font-size: 12px;
        color: #cbd5e1;
        font-weight: 700;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
    }

    .px-teams-stack {
        display: flex;
        flex-direction: column;
        gap: 12px;
    }

    .team-block {
        display: flex;
        flex-direction: column;
        gap: 10px;
    }

    .team-head {
        display: flex;
        align-items: center;
        justify-content: space-between;
    }

    .team-badge {
        font-size: 11px;
        font-weight: 900;
        padding: 2px 8px;
        border: 2px solid #050811;
    }

        .team-badge.a {
            background: #2563eb;
            color: #eff6ff;
        }

        .team-badge.b {
            background: #d97706;
            color: #fffbeb;
        }

    .set-tag {
        font-size: 11px;
        font-weight: 800;
        color: #94a3b8;
    }

    .team-locked {
        min-height: 44px;
        padding: 8px 10px;
        background: #0d1320;
        border: 2px dashed #334155;
        color: #e2e8f0;
        font-size: 16px;
        font-weight: 800;
        display: flex;
        align-items: center;
    }

    .stepper {
        display: grid;
        grid-template-columns: 54px minmax(0, 1fr) 54px;
        gap: 8px;
        align-items: stretch;
    }

    .px-step {
        background: #26354d;
        color: #f8fafc;
        border: 3px solid #050811;
        box-shadow: 3px 3px 0 #050811;
        font-family: inherit;
        font-size: 24px;
        font-weight: 900;
        cursor: pointer;
    }

        .px-step.plus {
            background: #059669;
            color: #ecfdf5;
        }

        .px-step:active {
            transform: translate(2px, 2px);
            box-shadow: 1px 1px 0 #050811;
        }

    .score-box {
        display: flex;
        flex-direction: column;
        align-items: center;
        justify-content: center;
        background: #080d18;
        border: 3px solid #facc15;
        padding: 4px 6px;
    }

        .score-box span {
            font-size: 10px;
            font-weight: 800;
            color: #fde047;
        }

        .score-box input {
            width: 100%;
            border: none;
            background: transparent;
            color: #ffffff;
            font-family: inherit;
            font-size: 30px;
            font-weight: 900;
            text-align: center;
            outline: none;
            -moz-appearance: textfield;
        }

            .score-box input::-webkit-outer-spin-button,
            .score-box input::-webkit-inner-spin-button {
                -webkit-appearance: none;
                margin: 0;
            }

    .note-label {
        display: flex;
        flex-direction: column;
        gap: 6px;
        font-size: 11px;
        font-weight: 800;
        color: #93c5fd;
    }

    .px-input {
        min-height: 46px;
        padding: 0 10px;
        background: #0b1120;
        color: #f8fafc;
        border: 2px solid #60a5fa;
        font-family: inherit;
        font-size: 14px;
    }

    .winner-box {
        display: flex;
        align-items: center;
        justify-content: space-between;
        background: linear-gradient(90deg, #3b2f0b 0%, #143628 100%);
        border-color: #facc15;
        font-size: 12px;
        font-weight: 800;
        color: #fde047;
    }

        .winner-box strong {
            font-size: 15px;
            color: #ffffff;
        }

    .px-feedback {
        margin: 0;
        padding: 10px 12px;
        border: 3px solid #050811;
        box-shadow: 4px 4px 0 #050811;
        font-size: 12px;
        font-weight: 800;
    }

        .px-feedback.ok {
            background: #064e3b;
            color: #a7f3d0;
        }

        .px-feedback.err {
            background: #7f1d1d;
            color: #fecaca;
        }

    .px-footer {
        position: fixed;
        left: 0;
        right: 0;
        bottom: 0;
        z-index: 10;
        padding: 10px 12px calc(10px + env(safe-area-inset-bottom));
        background: rgba(11, 17, 32, 0.94);
        border-top: 3px solid #050811;
    }

    .px-footer-inner {
        width: 100%;
        max-width: 480px;
        margin: 0 auto;
    }

    .px-submit {
        width: 100%;
        min-height: 52px;
        background: #22c55e;
        color: #052e16;
        border: 3px solid #050811;
        box-shadow: 4px 4px 0 #050811;
        font-family: inherit;
        font-size: 15px;
        font-weight: 900;
        letter-spacing: 0.04em;
        cursor: pointer;
    }

        .px-submit:active {
            transform: translate(2px, 2px);
            box-shadow: 2px 2px 0 #050811;
        }

        .px-submit:disabled {
            background: #475569;
            color: #cbd5e1;
            box-shadow: none;
            cursor: not-allowed;
        }
</style>