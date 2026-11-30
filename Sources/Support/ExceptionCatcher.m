#import "ExceptionCatcher.h"

NSError *_Nullable PFlowRunCatchingExceptions(NS_NOESCAPE void (^block)(void)) {
    @try {
        block();
        return nil;
    } @catch (NSException *exception) {
        return [NSError errorWithDomain:@"com.pesh.pflow.AudioException"
                                   code:1
                               userInfo:@{
                                   NSLocalizedDescriptionKey: exception.reason ?: exception.name,
                                   @"ExceptionName": exception.name,
                               }];
    }
}
