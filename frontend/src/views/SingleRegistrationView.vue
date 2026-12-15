<template>
    <div class="modal-backdrop">
        <div class="modal-panel">
            <div class="modal-header">
                <h2>單組報名表單</h2>
                <button type="button" class="close-btn" @click="$emit('close')">✕</button>
            </div>

            <!-- 報名完成畫面 -->
            <div v-if="createdResult" class="success-box">
                <h3>報名成功！</h3>
                <p>參賽者：<strong>{{ createdResult.name }}</strong></p>
                <p>
                    您的專屬配對碼：
                    <span class="pairing-badge">{{ createdResult.pairingCode }}</span>
                </p>
                <p class="hint">請將此配對碼提供給您的雙打搭檔（若尚未有搭檔，可先保留此代碼）。</p>
                <div class="footer-actions">
                    <button type="button" class="btn-primary" @click="resetForm">繼續報名下一位</button>
                    <button type="button" class="btn-secondary" @click="$emit('close')">關閉</button>
                </div>
            </div>

            <!-- 報名表單 -->
            <form v-else @submit.prevent="submitRegistration" class="reg-form">
                <section class="form-section">
                    <h3>1. 個人基本資料</h3>

                    <div class="form-group">
                        <label for="player-name">姓名 *</label>
                        <input id="player-name"
                               v-model.trim="form.name"
                               type="text"
                               placeholder="請輸入姓名"
                               required />
                    </div>

                    <div class="form-row">
                        <div class="form-group">
                            <label>性別 *</label>
                            <div class="radio-group">
                                <label class="inline-option">
                                    <input v-model="form.gender"
                                           type="radio"
                                           value="男"
                                           required
                                           @change="handleGenderChange" />
                                    <span>男</span>
                                </label>
                                <label class="inline-option">
                                    <input v-model="form.gender"
                                           type="radio"
                                           value="女"
                                           required
                                           @change="handleGenderChange" />
                                    <span>女</span>
                                </label>
                            </div>
                        </div>

                        <div class="form-group">
                            <label for="skill-level">羽球級數（數字）*</label>
                            <input id="skill-level"
                                   v-model.number="form.skillLevel"
                                   type="number"
                                   min="1"
                                   max="99"
                                   step="1"
                                   placeholder="請輸入級數數字（例如：1 ~ 18）"
                                   required />
                        </div>
                    </div>

                    <div class="form-group">
                        <label>報名組別（可複選）*</label>
                        <div class="checkbox-grid">
                            <label v-for="cat in categories"
                                   :key="cat.name"
                                   class="inline-option"
                                   :class="{ 'option-disabled': isCategoryDisabled(cat) }">
                                <input type="checkbox"
                                       :value="cat.name"
                                       v-model="selectedCategories"
                                       :disabled="isCategoryDisabled(cat)" />
                                <span>{{ cat.name }}</span>
                            </label>
                        </div>
                    </div>
                </section>

                <!-- 雙打組別動態產生搭檔配對碼欄位 -->
                <section v-if="doublesCategories.length > 0" class="form-section">
                    <h3>2. 搭檔配對碼（可先留空，之後再由搭檔輸入）</h3>

                    <template v-for="(catName, idx) in doublesCategories" :key="catName">
                        <div v-if="partnerInputs[catName]" class="partner-card">
                            <div class="partner-card-header">
                                <strong>{{ catName }}</strong>
                                <button v-if="idx > 0"
                                        type="button"
                                        class="btn-inherit"
                                        @click="inheritPreviousCode(idx)">
                                    繼承前一組配對碼
                                </button>
                            </div>

                            <div class="partner-input-row">
                                <input v-model.trim="partnerInputs[catName].code"
                                       type="text"
                                       placeholder="輸入搭檔配對碼（例如 A12345，可先留空）"
                                       @input="onPartnerCodeInput(catName)"
                                       @blur="lookupPartner(catName)" />
                                <button type="button"
                                        class="btn-lookup"
                                        :disabled="!partnerInputs[catName].code || partnerInputs[catName].loading"
                                        @click="lookupPartner(catName)">
                                    {{ partnerInputs[catName].loading ? '查詢中...' : '查詢配對碼' }}
                                </button>
                            </div>

                            <!-- 查無此提示碼 / 錯誤提示 -->
                            <p v-if="partnerInputs[catName].error" class="error-text">
                                {{ partnerInputs[catName].error }}
                            </p>

                            <!-- 找到搭檔時顯示基本資訊 -->
                            <div v-if="partnerInputs[catName].matchedPartner" class="matched-info">
                                已找到搭檔：
                                <strong>{{ partnerInputs[catName].matchedPartner.name }}</strong>
                                （{{ partnerInputs[catName].matchedPartner.gender }} /
                                級數 {{ partnerInputs[catName].matchedPartner.skillLevel }}）
                            </div>
                        </div>
                    </template>
                </section>

                <p v-if="submitError" class="error-banner">{{ submitError }}</p>

                <div class="footer-actions">
                    <button type="button" class="btn-secondary" @click="$emit('close')">取消</button>
                    <button type="submit" class="btn-primary" :disabled="submitting">
                        {{ submitting ? '送出中...' : '確認送出報名' }}
                    </button>
                </div>
            </form>
        </div>
    </div>
</template>

<script setup>
import { computed, reactive, ref, watch } from 'vue'

const props = defineProps({
        apiBaseUrl: {
            type: String,
            required: true
        }
})

defineEmits(['close'])

const categories = [
        { name: '男子雙打', isDoubles: true, allowedGender: '男' },
        { name: '女子雙打', isDoubles: true, allowedGender: '女' },
        { name: '混合雙打', isDoubles: true, allowedGender: null },
        { name: '男子單打', isDoubles: false, allowedGender: '男' },
        { name: '女子單打', isDoubles: false, allowedGender: '女' }
]

const form = reactive({
        name: '',
        gender: '男',
        skillLevel: ''
})

const selectedCategories = ref([])
const partnerInputs = reactive({})
const submitting = ref(false)
const submitError = ref('')
const createdResult = ref(null)

const isCategoryDisabled = (cat) => {
        return Boolean(cat.allowedGender && cat.allowedGender !== form.gender)
}

const doublesCategories = computed(() =>
        selectedCategories.value.filter((name) =>
            categories.find((c) => c.name === name)?.isDoubles
        )
)

const syncPartnerInputs = () => {
        for (const catName of doublesCategories.value) {
            if (!partnerInputs[catName]) {
                partnerInputs[catName] = {
                    code: '',
                    loading: false,
                    error: '',
                    matchedPartner: null
                }
            }
        }
}

watch(doublesCategories, () => {
        syncPartnerInputs()
}, { immediate: true })

const handleGenderChange = () => {
        selectedCategories.value = selectedCategories.value.filter((catName) => {
            const cat = categories.find((c) => c.name === catName)
            return !cat || !isCategoryDisabled(cat)
        })

        for (const key of Object.keys(partnerInputs)) {
            if (!selectedCategories.value.includes(key)) {
                delete partnerInputs[key]
            }
        }
        syncPartnerInputs()
}

const onPartnerCodeInput = (catName) => {
        const item = partnerInputs[catName]
        if (!item) return
        item.code = item.code.toUpperCase()
        item.error = ''
        item.matchedPartner = null
}

const lookupPartner = async (catName) => {
        const item = partnerInputs[catName]
        if (!item) return true

        const code = (item.code || '').trim()
        if (!code) {
            item.error = ''
            item.matchedPartner = null
            return true
        }

        item.loading = true
        item.error = ''
        item.matchedPartner = null

        try {
            const res = await fetch(
                `${props.apiBaseUrl}/api/registrations/lookup?code=${encodeURIComponent(code)}`
            )
            if (!res.ok) {
                item.error = '查無此提示碼'
                return false
            }
            const data = await res.json()
            item.matchedPartner = data
            return true
        } catch {
            item.error = '查詢配對碼時發生錯誤，請稍後再試'
            return false
        } finally {
            item.loading = false
        }
}

const inheritPreviousCode = async (currentIndex) => {
        const prevCatName = doublesCategories.value[currentIndex - 1]
        const currCatName = doublesCategories.value[currentIndex]
        const prevCode = (partnerInputs[prevCatName]?.code || '').trim()

        if (!prevCode) {
            if (partnerInputs[currCatName]) {
                partnerInputs[currCatName].error = '前一組尚未填寫配對碼'
            }
            return
        }

        if (partnerInputs[currCatName]) {
            partnerInputs[currCatName].code = prevCode
        }
        await lookupPartner(currCatName)
}

const submitRegistration = async () => {
        submitError.value = ''

        const numericLevel = Number(form.skillLevel)
        if (!Number.isInteger(numericLevel) || numericLevel <= 0) {
            submitError.value = '羽球級數請輸入正整數數字'
            return
        }

        if (selectedCategories.value.length === 0) {
            submitError.value = '請至少選擇一個報名組別'
            return
        }

        for (const catName of selectedCategories.value) {
            const cat = categories.find((c) => c.name === catName)
            if (cat && isCategoryDisabled(cat)) {
                submitError.value = `性別為「${form.gender}」不可報名「${catName}」`
                return
            }
        }

        for (const catName of doublesCategories.value) {
            const code = (partnerInputs[catName]?.code || '').trim()
            if (code !== '') {
                const exists = await lookupPartner(catName)
                if (!exists) {
                    if (partnerInputs[catName]) {
                        partnerInputs[catName].error = '查無此提示碼'
                    }
                    submitError.value = `${catName} 的配對碼「${code}」查無此提示碼，請確認後再送出或先留空。`
                    return
                }
            }
        }

        submitting.value = true
        try {
            const entries = selectedCategories.value.map((catName) => {
                const isDoubles = categories.find((c) => c.name === catName)?.isDoubles
                const rawCode = isDoubles ? (partnerInputs[catName]?.code || '').trim() : ''
                return {
                    eventCategory: catName,
                    partnerCodeInput: rawCode !== '' ? rawCode : null
                }
            })

            const res = await fetch(`${props.apiBaseUrl}/api/registrations`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                    name: form.name,
                    gender: form.gender,
                    skillLevel: String(numericLevel),
                    entries
                })
            })

            const data = await res.json().catch(() => ({}))
            if (!res.ok) {
                submitError.value = data.message || '送出報名失敗'
                return
            }

            createdResult.value = data
        } catch {
            submitError.value = '送出報名失敗，請確認後端服務是否正常運作'
        } finally {
            submitting.value = false
        }
}

const resetForm = () => {
        form.name = ''
        form.gender = '男'
        form.skillLevel = ''
        selectedCategories.value = []
        Object.keys(partnerInputs).forEach((k) => delete partnerInputs[k])
        submitError.value = ''
        createdResult.value = null
}
</script>

<style scoped>
    .modal-backdrop {
        position: fixed;
        inset: 0;
        background: rgba(15, 23, 42, 0.55);
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 20px;
        z-index: 1000;
        overflow-y: auto;
    }

    .modal-panel {
        width: 100%;
        max-width: 640px;
        max-height: 90vh;
        overflow-y: auto;
        background: #ffffff;
        border-radius: 14px;
        padding: 24px;
        box-shadow: 0 16px 40px rgba(0, 0, 0, 0.2);
    }

    .modal-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        border-bottom: 1px solid #e2e8f0;
        padding-bottom: 12px;
        margin-bottom: 20px;
    }

        .modal-header h2 {
            margin: 0;
            font-size: 20px;
            color: #0f172a;
        }

    .close-btn {
        background: transparent;
        border: none;
        font-size: 20px;
        cursor: pointer;
        color: #64748b;
    }

    .form-section {
        margin-bottom: 22px;
    }

        .form-section h3 {
            margin: 0 0 12px;
            font-size: 16px;
            color: #1e293b;
        }

    .form-row {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 14px;
    }

    .form-group {
        margin-bottom: 14px;
    }

        .form-group label {
            display: block;
            margin-bottom: 6px;
            font-weight: 600;
            font-size: 14px;
            color: #334155;
        }

        .form-group input[type='text'],
        .form-group input[type='number'],
        .form-group select {
            width: 100%;
            padding: 10px 12px;
            border: 1px solid #cbd5e1;
            border-radius: 8px;
            font-size: 14px;
            box-sizing: border-box;
        }

    .radio-group,
    .checkbox-grid {
        display: flex;
        flex-wrap: wrap;
        gap: 12px;
    }

    .inline-option {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        font-size: 14px;
        color: #1e293b;
        cursor: pointer;
    }

        .inline-option.option-disabled {
            color: #94a3b8;
            cursor: not-allowed;
            text-decoration: line-through;
        }

    .partner-card {
        border: 1px solid #e2e8f0;
        background: #f8fafc;
        border-radius: 10px;
        padding: 14px;
        margin-bottom: 12px;
    }

    .partner-card-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 10px;
    }

    .partner-input-row {
        display: flex;
        gap: 8px;
    }

        .partner-input-row input {
            flex: 1;
            padding: 9px 12px;
            border: 1px solid #cbd5e1;
            border-radius: 8px;
            font-size: 14px;
        }

    .btn-inherit,
    .btn-lookup {
        padding: 7px 12px;
        border-radius: 8px;
        border: 1px solid #94a3b8;
        background: #ffffff;
        color: #1e293b;
        font-size: 13px;
        cursor: pointer;
    }

    .matched-info {
        margin-top: 8px;
        font-size: 13px;
        color: #15803d;
    }

    .error-text {
        margin: 6px 0 0;
        font-size: 13px;
        font-weight: 600;
        color: #dc2626;
    }

    .error-banner {
        padding: 10px 12px;
        border-radius: 8px;
        background: #fef2f2;
        border: 1px solid #fecaca;
        color: #dc2626;
        font-size: 14px;
        font-weight: 600;
        margin-bottom: 14px;
    }

    .footer-actions {
        display: flex;
        justify-content: flex-end;
        gap: 10px;
    }

    .btn-primary,
    .btn-secondary {
        padding: 10px 18px;
        border-radius: 8px;
        border: none;
        font-size: 14px;
        font-weight: 600;
        cursor: pointer;
    }

    .btn-primary {
        background: #2563eb;
        color: #ffffff;
    }

    .btn-secondary {
        background: #e2e8f0;
        color: #334155;
    }

    .success-box {
        text-align: center;
        padding: 16px 8px;
    }

    .pairing-badge {
        display: inline-block;
        padding: 4px 12px;
        background: #eff6ff;
        color: #1d4ed8;
        border: 1px solid #bfdbfe;
        border-radius: 6px;
        font-weight: 700;
        letter-spacing: 1px;
    }

    .hint {
        color: #64748b;
        font-size: 14px;
        margin-bottom: 20px;
    }
</style>