<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import * as signalR from '@microsoft/signalr'

const route = useRoute()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const STORAGE_COURT_COUNT_KEY = 'manager_court_count_v1'

const chineseNumbers = ['一', '二', '三', '四', '五', '六', '七', '八']

const resolveCourtCount = () => {
      const queryCount = Number(route.query.courts)
      if (queryCount >= 1 && queryCount <= 8) {
        localStorage.setItem(STORAGE_COURT_COUNT_KEY, String(queryCount))
        return queryCount
      }
      const savedCount = Number(localStorage.getItem(STORAGE_COURT_COUNT_KEY))
      if (savedCount >= 1 && savedCount <= 8) {
        return savedCount
      }
      return 3
}

const totalCourts = ref(resolveCourtCount())

const courtOptions = computed(() => {
      return Array.from({ length: totalCourts.value }, (_, idx) => {
        const num = idx + 1
        return {
          value: `court_${num}`,
          label: `第${chineseNumbers[idx] || num}場地 (Court ${num})`
        }
      })
})

const currentCourtId = ref('court_1')
const currentMatchId = ref('match_01')
const refereeName = ref('')
const isSwapped = ref(false)

const teamAName = ref('載入中...')
const teamBName = ref('載入中...')
const scoreA = ref(0)
const scoreB = ref(0)
const setA = ref(0)
const setB = ref(0)
const currentSet = ref(1)
const server = ref('A')

const matchStatus = ref('準備中')
const elapsedSeconds = ref(0)
const isReadyForReferee = ref(false)
const readyNotice = ref('')
let timerInterval = null
let connection = null

// 依 isSwapped 決定畫面左側與右側各自對應哪一隊 ('A' 或 'B')
const leftSide = computed(() => (isSwapped.value ? 'B' : 'A'))
const rightSide = computed(() => (isSwapped.value ? 'A' : 'B'))

const getTeamInfo = (side) => {
      if (side === 'A') {
        return {
          code: 'A',
          name: teamAName.value,
          score: scoreA.value,
          isServing: server.value === 'A'
        }
      }
      return {
        code: 'B',
        name: teamBName.value,
        score: scoreB.value,
        isServing: server.value === 'B'
      }
}

const leftTeam = computed(() => getTeamInfo(leftSide.value))
const rightTeam = computed(() => getTeamInfo(rightSide.value))

// 21 分制 11 分換邊提醒（任一方達 11 分且尚未換邊時提示）
const shouldRemindSwitchSides = computed(() => {
      return matchStatus.value === '進行中' && !isSwapped.value && (scoreA.value >= 11 || scoreB.value >= 11)
})

const isValidTeamName = (name) => {
      return Boolean(
        name &&
        name !== '載入中...' &&
        name !== '未設定隊伍 A' &&
        name !== '未設定隊伍 B' &&
        name !== '尚未設定隊伍 A' &&
        name !== '尚未設定隊伍 B'
      )
}

const syncReadyNotice = () => {
      if (
        isReadyForReferee.value &&
        matchStatus.value === '準備中' &&
        isValidTeamName(teamAName.value) &&
        isValidTeamName(teamBName.value)
      ) {
        readyNotice.value = `📢 大會已備妥選手：${teamAName.value} VS ${teamBName.value}，請點擊「▶ 開始比賽」`
      } else {
        readyNotice.value = ''
      }
}

const applyStateToView = (state) => {
      if (!state) return

      currentMatchId.value = state.matchId || '未指定賽事'
      scoreA.value = state.teamAScore ?? 0
      scoreB.value = state.teamBScore ?? 0
      setA.value = state.setA ?? 0
      setB.value = state.setB ?? 0
      currentSet.value = state.currentSet ?? 1
      server.value = state.server ?? 'A'
      teamAName.value = state.teamAName || '未設定隊伍 A'
      teamBName.value = state.teamBName || '未設定隊伍 B'
      matchStatus.value = state.status || '準備中'
      elapsedSeconds.value = state.elapsedSeconds ?? 0
      isReadyForReferee.value = Boolean(state.isReadyForReferee)

      // 優先讀取 Manager 指派的 assignedAdmin，若無則讀 refereeName
      const incomingReferee =
        typeof state.assignedAdmin === 'string' && state.assignedAdmin.trim() && state.assignedAdmin.trim() !== '尚未指派'
          ? state.assignedAdmin.trim()
          : typeof state.refereeName === 'string'
            ? state.refereeName.trim()
            : ''
      refereeName.value = incomingReferee

      if (typeof state.isSwapped === 'boolean') {
        isSwapped.value = state.isSwapped
      }

      syncReadyNotice()

      if (matchStatus.value === '進行中') {
        startTimerInterval()
      } else {
        stopTimerInterval()
      }
}

const fetchCourtState = async (courtId) => {
      try {
        const state = await connection.invoke('GetCourtInfo', courtId)
        applyStateToView(state)
      } catch (err) {
        console.error('取得場地資訊失敗: ', err)
      }
}

const startTimerInterval = () => {
      stopTimerInterval()
      timerInterval = setInterval(() => {
        if (matchStatus.value === '進行中') {
          elapsedSeconds.value++
        }
      }, 1000)
}

const stopTimerInterval = () => {
      if (timerInterval) {
        clearInterval(timerInterval)
        timerInterval = null
      }
}

const formatTime = (totalSeconds) => {
      const mins = Math.floor(totalSeconds / 60)
      const secs = totalSeconds % 60
      return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`
}

const handleStorageSync = async (e) => {
      if (e.key === STORAGE_COURT_COUNT_KEY && !route.query.courts) {
        totalCourts.value = resolveCourtCount()
        const isStillValid = courtOptions.value.some((opt) => opt.value === currentCourtId.value)
        if (!isStillValid) {
          await changeCourt('court_1')
        }
      }
}

onMounted(async () => {
      totalCourts.value = resolveCourtCount()

      if (route.query.court) {
        const requestedCourt = String(route.query.court)
        const isValidCourt = courtOptions.value.some((opt) => opt.value === requestedCourt)
        currentCourtId.value = isValidCourt ? requestedCourt : 'court_1'
      }

      window.addEventListener('storage', handleStorageSync)

      connection = new signalR.HubConnectionBuilder()
        .withUrl(hubUrl)
        .withAutomaticReconnect()
        .build()

      connection.on('ReceiveScoreUpdate', (state) => {
        if (state.courtId === currentCourtId.value) {
          applyStateToView(state)
        }
      })

      try {
        await connection.start()
        await connection.invoke('JoinCourt', currentCourtId.value)
        await fetchCourtState(currentCourtId.value)
      } catch (err) {
        console.error('裁判端連線失敗: ', err)
      }
})

onUnmounted(() => {
      stopTimerInterval()
      window.removeEventListener('storage', handleStorageSync)
})

const changeCourt = async (newCourtId) => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        try {
          stopTimerInterval()
          await connection.invoke('LeaveCourt', currentCourtId.value)
          currentCourtId.value = newCourtId
          teamAName.value = '載入中...'
          teamBName.value = '載入中...'
          scoreA.value = 0
          scoreB.value = 0
          isSwapped.value = false
          refereeName.value = ''
          matchStatus.value = '準備中'
          elapsedSeconds.value = 0
          isReadyForReferee.value = false
          readyNotice.value = ''

          await connection.invoke('JoinCourt', currentCourtId.value)
          await fetchCourtState(currentCourtId.value)
        } catch (err) {
          console.error('切換場地失敗: ', err)
        }
      }
}

const broadcastScore = async () => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        await connection.invoke('UpdateScore', {
          courtId: currentCourtId.value,
          matchId: currentMatchId.value,
          refereeName: refereeName.value.trim(),
          assignedAdmin: refereeName.value.trim() || '尚未指派',
          isSwapped: Boolean(isSwapped.value),
          teamAScore: scoreA.value,
          teamBScore: scoreB.value,
          setA: setA.value,
          setB: setB.value,
          currentSet: currentSet.value,
          server: server.value,
          teamAName: teamAName.value,
          teamBName: teamBName.value,
          status: matchStatus.value,
          elapsedSeconds: elapsedSeconds.value,
          isReadyForReferee: Boolean(isReadyForReferee.value)
        })
      }
}

const toggleSwitchSides = async () => {
      isSwapped.value = !isSwapped.value
      await broadcastScore()
}

const startMatch = async () => {
      matchStatus.value = '進行中'
      isReadyForReferee.value = false
      readyNotice.value = ''
      startTimerInterval()
      await broadcastScore()
}

const pauseMatch = async () => {
      matchStatus.value = '中場暫停'
      stopTimerInterval()
      await broadcastScore()
}

const resumeMatch = async () => {
      matchStatus.value = '進行中'
      startTimerInterval()
      await broadcastScore()
}

const endMatch = async () => {
      if (!confirm('確定要結束本場比賽嗎？結束後將鎖定計分並同步至大會紀錄區。')) return
      matchStatus.value = '已結束'
      isReadyForReferee.value = false
      readyNotice.value = ''
      stopTimerInterval()
      await broadcastScore()
}

const addScore = async (team) => {
      if (matchStatus.value !== '進行中') {
        alert(`目前狀態為「${matchStatus.value}」，請先點擊「開始比賽」或「繼續比賽」才能計分！`)
        return
      }
      if (team === 'A') {
        scoreA.value++
        server.value = 'A'
      } else {
        scoreB.value++
        server.value = 'B'
      }
      await broadcastScore()
}

const minusScore = async (team) => {
      if (matchStatus.value !== '進行中') {
        alert(`目前狀態為「${matchStatus.value}」，無法修改分數！`)
        return
      }
      if (team === 'A' && scoreA.value > 0) scoreA.value--
      if (team === 'B' && scoreB.value > 0) scoreB.value--
      await broadcastScore()
}

const resetScore = async () => {
      if (!confirm('確定要重置當前局的分數與時間嗎？')) return
      scoreA.value = 0
      scoreB.value = 0
      isSwapped.value = false
      elapsedSeconds.value = 0
      matchStatus.value = '準備中'
      isReadyForReferee.value = false
      readyNotice.value = ''
      stopTimerInterval()
      await broadcastScore()
}
</script>

<template>
    <div class="px-page">
        <div class="px-poly-bg" aria-hidden="true"></div>

        <div class="px-container">
            <header class="px-panel px-header">
                <div class="px-eyebrow">■ REFEREE CONSOLE</div>
                <h1>裁判計分控制台</h1>

                <div class="match-selector">
                    <label class="selector-group">
                        <span>執法場地 [SELECT]</span>
                        <select v-model="currentCourtId"
                                @change="changeCourt(currentCourtId)"
                                class="px-select">
                            <option v-for="opt in courtOptions" :key="opt.value" :value="opt.value">
                                {{ opt.label }}
                            </option>
                        </select>
                    </label>
                    <span class="px-pill id-pill">ID: {{ currentMatchId }}</span>
                    <span class="px-pill ref-pill">裁判：{{ refereeName || '尚未指派' }}</span>
                </div>

                <div v-if="readyNotice" class="px-banner ready">
                    {{ readyNotice }}
                </div>

                <div v-if="shouldRemindSwitchSides" class="px-banner hint">
                    ▲ 已達 11 分（21 分制換邊點），如需交換左右場地請按「⇄ 換邊」
                </div>

                <div class="control-bar">
                    <div class="status-info">
                        <span class="status-badge" :class="matchStatus">狀態：{{ matchStatus }}</span>
                        <span class="timer-display">TIME {{ formatTime(elapsedSeconds) }}</span>
                    </div>

                    <div class="control-btns">
                        <button @click="startMatch" class="px-btn btn-start" :disabled="matchStatus !== '準備中'">▶ 開始比賽</button>
                        <button @click="pauseMatch" class="px-btn btn-pause" :disabled="matchStatus !== '進行中'">⏸ 中場暫停</button>
                        <button @click="resumeMatch" class="px-btn btn-resume" :disabled="matchStatus !== '中場暫停'">⏯ 繼續比賽</button>
                        <button @click="endMatch" class="px-btn btn-end" :disabled="matchStatus === '準備中' || matchStatus === '已結束'">⏹ 結束比賽</button>
                        <button @click="toggleSwitchSides" class="px-btn btn-swap">
                            ⇄ 換邊 {{ isSwapped ? '(已交換)' : '' }}
                        </button>
                    </div>
                </div>
            </header>

            <div class="scoreboard">
                <!-- 左側選手 -->
                <div class="px-panel team-card" :class="{ serving: leftTeam.isServing }">
                    <div class="card-top">
                        <span class="side-badge" :class="leftTeam.code.toLowerCase()">
                            LEFT · {{ leftTeam.code }} 區
                        </span>
                        <span v-if="leftTeam.isServing" class="server-tag">★ SERVE</span>
                    </div>
                    <h2 class="team-name">{{ leftTeam.name }}</h2>
                    <div class="score-frame">
                        <div class="score-box">{{ leftTeam.score }}</div>
                    </div>
                    <div class="btn-group">
                        <button @click="addScore(leftTeam.code)" class="px-btn btn-add" :disabled="matchStatus !== '進行中'">+ 分</button>
                        <button @click="minusScore(leftTeam.code)" class="px-btn btn-minus" :disabled="matchStatus !== '進行中'">- 分</button>
                    </div>
                </div>

                <div class="vs-divider">VS</div>

                <!-- 右側選手 -->
                <div class="px-panel team-card" :class="{ serving: rightTeam.isServing }">
                    <div class="card-top">
                        <span class="side-badge" :class="rightTeam.code.toLowerCase()">
                            RIGHT · {{ rightTeam.code }} 區
                        </span>
                        <span v-if="rightTeam.isServing" class="server-tag">★ SERVE</span>
                    </div>
                    <h2 class="team-name">{{ rightTeam.name }}</h2>
                    <div class="score-frame">
                        <div class="score-box">{{ rightTeam.score }}</div>
                    </div>
                    <div class="btn-group">
                        <button @click="addScore(rightTeam.code)" class="px-btn btn-add" :disabled="matchStatus !== '進行中'">+ 分</button>
                        <button @click="minusScore(rightTeam.code)" class="px-btn btn-minus" :disabled="matchStatus !== '進行中'">- 分</button>
                    </div>
                </div>
            </div>

            <div class="footer-actions">
                <button @click="resetScore" class="px-btn btn-reset">↻ 重置當前局分數與狀態</button>
            </div>
        </div>
    </div>
</template>

<style scoped>
    .px-page {
        position: relative;
        min-height: 100vh;
        background-color: #101827;
        background-image: linear-gradient(rgba(148, 163, 184, 0.08) 1px, transparent 1px), linear-gradient(90deg, rgba(148, 163, 184, 0.08) 1px, transparent 1px);
        background-size: 16px 16px;
        color: #f8fafc;
        padding: 24px 16px 40px;
        font-family: ui-monospace, 'Cascadia Mono', 'Segoe UI', system-ui, sans-serif;
        overflow-x: hidden;
    }

    .px-poly-bg {
        position: fixed;
        inset: 0;
        pointer-events: none;
        z-index: 0;
        background: linear-gradient(135deg, rgba(16, 185, 129, 0.2) 0%, transparent 45%), linear-gradient(315deg, rgba(59, 130, 246, 0.18) 0%, transparent 48%);
        clip-path: polygon(0 0, 100% 0, 100% 38%, 62% 62%, 18% 88%, 0 70%);
    }

    .px-container {
        position: relative;
        z-index: 1;
        max-width: 920px;
        margin: 0 auto;
        display: flex;
        flex-direction: column;
        gap: 18px;
    }

    .px-panel {
        background: #182235;
        border: 3px solid #050811;
        box-shadow: 6px 6px 0 #050811;
        clip-path: polygon( 0 12px, 12px 0, calc(100% - 12px) 0, 100% 12px, 100% calc(100% - 12px), calc(100% - 12px) 100%, 12px 100%, 0 calc(100% - 12px) );
        padding: 20px;
    }

    .px-header {
        text-align: center;
        background: linear-gradient(160deg, #1f2e47 0%, #152033 100%);
    }

    .px-eyebrow {
        display: inline-block;
        font-size: 11px;
        font-weight: 800;
        letter-spacing: 0.14em;
        color: #6ee7b7;
        background: #12382b;
        border: 2px solid #050811;
        padding: 3px 10px;
        margin-bottom: 8px;
    }

    .px-header h1 {
        margin: 0 0 14px;
        font-size: clamp(22px, 3vw, 30px);
        font-weight: 900;
        letter-spacing: 0.05em;
        color: #fef08a;
        text-shadow: 3px 3px 0 #050811;
    }

    .match-selector {
        display: flex;
        justify-content: center;
        align-items: flex-end;
        flex-wrap: wrap;
        gap: 10px;
        margin-bottom: 14px;
    }

    .selector-group {
        display: flex;
        flex-direction: column;
        align-items: flex-start;
        gap: 4px;
        font-size: 11px;
        font-weight: 800;
        color: #6ee7b7;
    }

    .px-select {
        min-height: 40px;
        padding: 0 12px;
        background: #0b1120;
        color: #f8fafc;
        border: 2px solid #34d399;
        font-family: inherit;
        font-size: 14px;
        font-weight: 700;
        cursor: pointer;
    }

    .px-pill {
        padding: 8px 12px;
        font-size: 12px;
        font-weight: 800;
        border: 2px solid #050811;
        background: #0b1120;
    }

    .id-pill {
        color: #cbd5e1;
    }

    .ref-pill {
        color: #a5b4fc;
        background: #1e1b4b;
    }

    .px-banner {
        padding: 10px 14px;
        margin: 10px auto;
        max-width: 760px;
        font-size: 13px;
        font-weight: 800;
        border: 3px solid #050811;
        box-shadow: 4px 4px 0 #050811;
    }

        .px-banner.ready {
            background: #0c4a6e;
            color: #bae6fd;
        }

        .px-banner.hint {
            background: #713f12;
            color: #fef08a;
        }

    .control-bar {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: 12px;
        margin-top: 12px;
        padding: 14px;
        background: #0f172a;
        border: 2px solid #050811;
    }

    .status-info {
        display: flex;
        align-items: center;
        justify-content: center;
        flex-wrap: wrap;
        gap: 12px;
    }

    .status-badge {
        padding: 5px 12px;
        font-size: 13px;
        font-weight: 800;
        border: 2px solid #050811;
        background: #334155;
        color: #e2e8f0;
    }

        .status-badge.進行中 {
            background: #059669;
            color: #ecfdf5;
        }

        .status-badge.中場暫停 {
            background: #d97706;
            color: #fffbeb;
        }

        .status-badge.已結束 {
            background: #dc2626;
            color: #fef2f2;
        }

    .timer-display {
        font-size: 18px;
        font-weight: 900;
        color: #facc15;
        background: #080d18;
        border: 2px solid #facc15;
        padding: 4px 12px;
    }

    .control-btns {
        display: flex;
        flex-wrap: wrap;
        justify-content: center;
        gap: 10px;
    }

    .px-btn {
        color: #f8fafc;
        border: 3px solid #050811;
        box-shadow: 4px 4px 0 #050811;
        padding: 9px 14px;
        font-family: inherit;
        font-size: 13px;
        font-weight: 900;
        cursor: pointer;
    }

        .px-btn:active:not(:disabled) {
            transform: translate(2px, 2px);
            box-shadow: 2px 2px 0 #050811;
        }

        .px-btn:disabled {
            background: #334155 !important;
            color: #94a3b8;
            box-shadow: none;
            cursor: not-allowed;
        }

    .btn-start {
        background: #16a34a;
        color: #052e16;
    }

    .btn-pause {
        background: #d97706;
        color: #fffbeb;
    }

    .btn-resume {
        background: #2563eb;
        color: #eff6ff;
    }

    .btn-end {
        background: #dc2626;
        color: #fef2f2;
    }

    .btn-swap {
        background: #6366f1;
        color: #eef2ff;
    }

    .btn-reset {
        background: #475569;
        color: #f8fafc;
    }

    .scoreboard {
        display: flex;
        align-items: stretch;
        gap: 16px;
    }

    .team-card {
        flex: 1;
        min-width: 0;
        display: flex;
        flex-direction: column;
        justify-content: space-between;
        text-align: center;
        background: #182235;
    }

        .team-card.serving {
            background: #102a22;
            border-color: #10b981;
        }

    .card-top {
        display: flex;
        align-items: center;
        justify-content: space-between;
        min-height: 28px;
        gap: 8px;
    }

    .side-badge {
        font-size: 11px;
        font-weight: 900;
        padding: 3px 9px;
        border: 2px solid #050811;
    }

        .side-badge.a {
            background: #2563eb;
            color: #eff6ff;
        }

        .side-badge.b {
            background: #d97706;
            color: #fffbeb;
        }

    .server-tag {
        background: #10b981;
        color: #052e16;
        border: 2px solid #050811;
        padding: 2px 8px;
        font-size: 11px;
        font-weight: 900;
    }

    .team-name {
        font-size: clamp(20px, 2.4vw, 26px);
        font-weight: 900;
        color: #f8fafc;
        margin: 12px 0;
        min-height: 32px;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
    }

    .score-frame {
        background: #080d18;
        border: 3px solid #facc15;
        padding: 12px 8px;
        margin-bottom: 14px;
    }

    .score-box {
        font-size: clamp(64px, 9vw, 88px);
        font-weight: 900;
        line-height: 1;
        color: #facc15;
        text-shadow: 4px 4px 0 #050811;
    }

    .btn-group {
        display: grid;
        grid-template-columns: 1.5fr 1fr;
        gap: 10px;
    }

    .btn-add {
        background: #22c55e;
        color: #052e16;
        font-size: 18px;
        padding: 12px;
    }

    .btn-minus {
        background: #ef4444;
        color: #fef2f2;
        font-size: 16px;
        padding: 12px;
    }

    .vs-divider {
        display: flex;
        align-items: center;
        justify-content: center;
        font-size: 20px;
        font-weight: 900;
        color: #fde047;
        text-shadow: 2px 2px 0 #050811;
    }

    .footer-actions {
        display: flex;
        justify-content: center;
    }

    @media (max-width: 720px) {
        .scoreboard {
            flex-direction: column;
        }

        .vs-divider {
            padding: 2px 0;
        }
    }
</style>