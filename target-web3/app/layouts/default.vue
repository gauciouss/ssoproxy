<script setup lang="ts">
const route = useRoute();

const cardVariant = computed<'expanded' | 'compact'>(() => {
    return route.meta.cardVariant === 'expanded' ? 'expanded' : 'compact';
});
</script>

<template>
    <div class="min-h-screen bg-[#E5E7EB] flex justify-center">
        <div class="w-full max-w-[430px] min-h-screen bg-[#F3F4F6] shadow-xl flex flex-col relative pb-24">
            <EtTopBar />
            <EtAccountCard :variant="cardVariant" />
            <main class="flex-1 px-4 pt-4">
                <slot />
            </main>
            <EtBottomNav />
            <EtShareAccountModal />
            <EtToast />
        </div>
    </div>
</template>
